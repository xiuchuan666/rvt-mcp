using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class OperateElementHandler : IRevitCommand
    {
        public string Name => "operate_element";
        public string Description => "Operate on elements: select, hide, unhide, isolate, setColor, in the active view or a named view";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""operation"":{""type"":""string"",""enum"":[""select"",""hide"",""unhide"",""isolate"",""setcolor""]},""elementIds"":{""type"":""array"",""items"":{""type"":""integer""}},""viewId"":{""type"":""integer""},""r"":{""type"":""integer""},""g"":{""type"":""integer""},""b"":{""type"":""integer""}},""required"":[""operation"",""elementIds""]}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            var uidoc = app.ActiveUIDocument;
            if (doc == null || uidoc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var operation = request.Value<string>("operation")?.ToLower() ?? "";
            var elementIds = request["elementIds"]?.ToObject<long[]>() ?? new long[0];

            if (elementIds.Length == 0)
                return CommandResult.Fail("elementIds array is required.");

            var ids = elementIds.Select(id => RevitCompat.ToElementId(id)).ToList();

            // Selection belongs to the document, not a view, so it needs no target view.
            if (operation == "select")
            {
                uidoc.Selection.SetElementIds(ids);
                return CommandResult.Ok(new { operation, count = ids.Count });
            }

            var viewIdToken = request["viewId"] ?? request["view_id"];
            View view;
            if (viewIdToken != null && viewIdToken.Type != JTokenType.Null)
            {
                if (viewIdToken.Type != JTokenType.Integer)
                    return CommandResult.Fail("viewId must be an integer element id.");
                var viewId = viewIdToken.Value<long>();
                if (!RevitCompat.CanRepresentElementId(viewId))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(viewId));
                view = doc.GetElement(RevitCompat.ToElementId(viewId)) as View;
                if (view == null)
                    return CommandResult.Fail("No view with id " + viewId + ".");
            }
            else
            {
                view = doc.ActiveView;
                if (view == null)
                    return CommandResult.Fail("No active view and no viewId was given.");
            }

            if (view.IsTemplate)
                return CommandResult.Fail("View '" + view.Name + "' is a view template; pass a real view id.");

            if (!SupportsElementVisibility(view, out var unsupported))
                return CommandResult.Fail(unsupported);

            switch (operation)
            {
                case "hide":
                    using (var tx = new Transaction(doc, "MCP: Hide elements"))
                    {
                        tx.Start();
                        view.HideElements(ids);
                        if (tx.Commit() != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    }
                    return CommandResult.Ok(new { operation, count = ids.Count, view_id = RevitCompat.GetId(view.Id), view_name = view.Name });

                case "unhide":
                    using (var tx = new Transaction(doc, "MCP: Unhide elements"))
                    {
                        tx.Start();
                        view.UnhideElements(ids);
                        if (tx.Commit() != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    }
                    return CommandResult.Ok(new { operation, count = ids.Count, view_id = RevitCompat.GetId(view.Id), view_name = view.Name });

                case "isolate":
                    using (var tx = new Transaction(doc, "MCP: Isolate elements"))
                    {
                        tx.Start();
                        view.IsolateElementsTemporary(ids);
                        if (tx.Commit() != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    }
                    return CommandResult.Ok(new
                    {
                        operation,
                        count = ids.Count,
                        view_id = RevitCompat.GetId(view.Id),
                        view_name = view.Name,
                        note = "Temporary view state: it is not saved with the document and clears when the view is reset."
                    });

                case "setcolor":
                    var r = request.Value<byte?>("r") ?? 255;
                    var g = request.Value<byte?>("g") ?? 0;
                    var b = request.Value<byte?>("b") ?? 0;
                    using (var tx = new Transaction(doc, "MCP: Set element color"))
                    {
                        tx.Start();
                        var ogs = new OverrideGraphicSettings();
                        ogs.SetProjectionLineColor(new Color(r, g, b));
                        ogs.SetSurfaceForegroundPatternColor(new Color(r, g, b));
                        foreach (var id in ids)
                            view.SetElementOverrides(id, ogs);
                        if (tx.Commit() != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    }
                    return CommandResult.Ok(new
                    {
                        operation,
                        count = ids.Count,
                        view_id = RevitCompat.GetId(view.Id),
                        view_name = view.Name,
                        color = $"RGB({r},{g},{b})"
                    });

                default:
                    return CommandResult.Fail($"Unknown operation '{operation}'. Supported: select, hide, unhide, isolate, setcolor");
            }
        }

        // Revit hides elements and holds graphic overrides per graphical view; a sheet or schedule
        // rejects both, so answer with the supported view kinds instead of a native exception.
        private static bool SupportsElementVisibility(View view, out string error)
        {
            error = null;
            switch (view.ViewType)
            {
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.AreaPlan:
                case ViewType.EngineeringPlan:
                case ViewType.Elevation:
                case ViewType.Section:
                case ViewType.ThreeD:
                case ViewType.DraftingView:
                    return true;
                default:
                    error = "View '" + view.Name + "' is a " + view.ViewType +
                            " view, which does not support hiding elements or graphic overrides. " +
                            "Pass viewId of a plan, ceiling plan, area plan, engineering plan, elevation, section, 3D or drafting view.";
                    return false;
            }
        }
    }
}
