using System;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetSectionBoxHandler : IRevitCommand
    {
        private const double MmPerFoot = 304.8;
        private const double ToleranceMm = 0.1;

        public string Name => "set_section_box";
        public string Description => "Set, activate or deactivate a 3D view's section box from millimetre bounds";
        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""properties"": {
    ""view_id"": { ""type"": ""integer"" },
    ""view_name"": { ""type"": ""string"" },
    ""min"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 3, ""maxItems"": 3, ""description"": ""Minimum corner [x, y, z] in project millimetres."" },
    ""max"": { ""type"": ""array"", ""items"": { ""type"": ""number"" }, ""minItems"": 3, ""maxItems"": 3, ""description"": ""Maximum corner [x, y, z] in project millimetres."" },
    ""active"": { ""type"": ""boolean"" }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var uidoc = app.ActiveUIDocument;
            var doc = uidoc?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            JObject request;
            try
            {
                request = JObject.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson);
            }
            catch (Exception ex)
            {
                return CommandResult.Fail("Parameters must be a JSON object: " + ex.Message);
            }

            var view = ViewLookup.Resolve(uidoc, request, true, out var error);
            if (view == null)
                return CommandResult.Fail(error);

            var view3d = view as View3D;
            if (view3d == null)
                return CommandResult.Fail("Section box applies to 3D views only; view '" + view.Name + "' is a " + view.ViewType + " view.");

            var min = ReadPointMm(request["min"], "min", out error);
            if (error != null)
                return CommandResult.Fail(error);
            var max = ReadPointMm(request["max"], "max", out error);
            if (error != null)
                return CommandResult.Fail(error);
            if ((min == null) != (max == null))
                return CommandResult.Fail("Pass min and max together, or neither to only switch the section box on or off.");

            var active = request.Value<bool?>("active");
            if (min == null && !active.HasValue)
                return CommandResult.Fail("Pass min and max, active, or both.");

            if (min != null)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    if (min[axis] >= max[axis])
                        return CommandResult.Fail(
                            "min must be below max on every axis; got min [" + Join(min) + "] and max [" + Join(max) +
                            "] mm (axis " + "xyz"[axis] + ").");
                }
            }

            double[] beforeMin, beforeMax;
            var beforeActive = SafeReadBox(view3d, out beforeMin, out beforeMax);

            using (var tx = new Transaction(doc, "MCP: Set section box"))
            {
                tx.Start();
                try
                {
                    if (min != null)
                    {
                        var box = new BoundingBoxXYZ();
                        box.Transform = Transform.Identity;
                        box.Min = new XYZ(min[0] / MmPerFoot, min[1] / MmPerFoot, min[2] / MmPerFoot);
                        box.Max = new XYZ(max[0] / MmPerFoot, max[1] / MmPerFoot, max[2] / MmPerFoot);
                        view3d.SetSectionBox(box);
                        // Revit switches the box on when SetSectionBox assigns new bounds, so an
                        // explicit active=false has to be applied after the assignment, not skipped.
                        view3d.IsSectionBoxActive = active ?? true;
                    }
                    else
                    {
                        view3d.IsSectionBoxActive = active.Value;
                    }

                    if (min != null)
                    {
                        double[] appliedMin, appliedMax;
                        var appliedActive = SafeReadBox(view3d, out appliedMin, out appliedMax);
                        var expectedActive = active ?? true;
                        if (appliedActive != expectedActive)
                        {
                            tx.RollBack();
                            return CommandResult.Fail(
                                "Revit did not keep the section box active state: asked for active=" + expectedActive +
                                ", read back active=" + appliedActive + ". Nothing was changed.");
                        }

                        var errorMm = BoxErrorMm(min, max, appliedMin, appliedMax);
                        if (errorMm > ToleranceMm)
                        {
                            tx.RollBack();
                            return CommandResult.Fail(
                                "Revit did not keep the section box: asked for [" + Join(min) + "] .. [" + Join(max) + "] mm, " +
                                "read back " + DescribeBox(appliedMin, appliedMax) + " (error " + Round(errorMm) + " mm). " +
                                "Nothing was changed.");
                        }
                    }

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; the section box was not changed.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail("Failed to set the section box on '" + view3d.Name + "': " + ex.Message + " Nothing was changed.");
                }
            }

            double[] afterMin, afterMax;
            var afterActive = SafeReadBox(view3d, out afterMin, out afterMax);
            return CommandResult.Ok(new
            {
                view_id = RevitCompat.GetId(view3d.Id),
                view_name = view3d.Name,
                section_box_active = afterActive,
                min_mm = afterMin,
                max_mm = afterMax,
                box_changed = min != null,
                active_before = beforeActive,
                box_before = new { min_mm = beforeMin, max_mm = beforeMax }
            });
        }

        private static bool SafeReadBox(View3D view, out double[] min, out double[] max)
        {
            min = null;
            max = null;
            try
            {
                var box = view.GetSectionBox();
                if (box == null) return view.IsSectionBoxActive;
                var cornerA = box.Transform.OfPoint(box.Min);
                var cornerB = box.Transform.OfPoint(box.Max);
                min = new[]
                {
                    Round(Math.Min(cornerA.X, cornerB.X) * MmPerFoot),
                    Round(Math.Min(cornerA.Y, cornerB.Y) * MmPerFoot),
                    Round(Math.Min(cornerA.Z, cornerB.Z) * MmPerFoot)
                };
                max = new[]
                {
                    Round(Math.Max(cornerA.X, cornerB.X) * MmPerFoot),
                    Round(Math.Max(cornerA.Y, cornerB.Y) * MmPerFoot),
                    Round(Math.Max(cornerA.Z, cornerB.Z) * MmPerFoot)
                };
                return view.IsSectionBoxActive;
            }
            catch
            {
                // A view whose section box was never set may refuse the read; activation is still known.
                return view.IsSectionBoxActive;
            }
        }

        private static double BoxErrorMm(double[] min, double[] max, double[] appliedMin, double[] appliedMax)
        {
            if (appliedMin == null || appliedMax == null) return double.MaxValue;
            var error = 0.0;
            for (int axis = 0; axis < 3; axis++)
            {
                error = Math.Max(error, Math.Abs(appliedMin[axis] - min[axis]));
                error = Math.Max(error, Math.Abs(appliedMax[axis] - max[axis]));
            }
            return error;
        }

        private static double[] ReadPointMm(JToken token, string key, out string error)
        {
            error = null;
            if (token == null || token.Type == JTokenType.Null)
                return null;

            var array = token as JArray;
            if (array == null || array.Count != 3)
            {
                error = key + " must be an array of three numbers [x, y, z] in mm.";
                return null;
            }

            var values = new double[3];
            for (int i = 0; i < 3; i++)
            {
                if (array[i].Type != JTokenType.Float && array[i].Type != JTokenType.Integer)
                {
                    error = key + " must contain only numbers; element " + i + " is not a number.";
                    return null;
                }
                values[i] = array[i].Value<double>();
                if (double.IsNaN(values[i]) || double.IsInfinity(values[i]))
                {
                    error = key + " must contain finite numbers.";
                    return null;
                }
            }
            return values;
        }

        private static string Join(double[] point)
            => point == null ? "null" : string.Join(", ", Array.ConvertAll(point, Round));

        private static string DescribeBox(double[] min, double[] max)
            => min == null || max == null ? "no section box" : "[" + Join(min) + "] .. [" + Join(max) + "] mm";

        private static double Round(double value) => Math.Round(value, 1);
    }
}
