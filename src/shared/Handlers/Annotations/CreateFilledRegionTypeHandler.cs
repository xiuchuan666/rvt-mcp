using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class CreateFilledRegionTypeHandler : IRevitCommand
    {
        public string Name => "create_filled_region_type";
        public string Description => "Create a filled region type with a solid (or named) fill pattern and colour";
        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""name""],
  ""properties"": {
    ""name"": { ""type"": ""string"" },
    ""r"": { ""type"": ""integer"", ""minimum"": 0, ""maximum"": 255 },
    ""g"": { ""type"": ""integer"", ""minimum"": 0, ""maximum"": 255 },
    ""b"": { ""type"": ""integer"", ""minimum"": 0, ""maximum"": 255 },
    ""pattern_name"": { ""type"": ""string"", ""description"": ""Drafting fill pattern name; omit for solid fill."" }
  }
}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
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

            var name = (request.Value<string>("name") ?? "").Trim();
            if (name.Length == 0)
                return CommandResult.Fail("name is required.");

            int r = 255;
            int g = 0;
            int b = 0;
            var redError = ReadColorComponent(request, "r", out r);
            if (redError != null)
                return CommandResult.Fail(redError);
            var greenError = ReadColorComponent(request, "g", out g);
            if (greenError != null)
                return CommandResult.Fail(greenError);
            var blueError = ReadColorComponent(request, "b", out b);
            if (blueError != null)
                return CommandResult.Fail(blueError);

            var patternName = (request.Value<string>("pattern_name") ?? "").Trim();

            var existingTypes = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
            var sameName = existingTypes.FirstOrDefault(type => string.Equals(type.Name, name, StringComparison.OrdinalIgnoreCase));
            if (sameName != null)
                return CommandResult.Fail("A filled region type named '" + name + "' already exists (id " + RevitCompat.GetId(sameName.Id) + "). Choose another name.");

            FillPatternElement pattern = null;
            if (patternName.Length > 0)
            {
                pattern = FillPatternElement.GetFillPatternElementByName(doc, FillPatternTarget.Drafting, patternName);
                if (pattern == null)
                {
                    var available = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                        .Where(element => element.GetFillPattern() != null && element.GetFillPattern().Target == FillPatternTarget.Drafting)
                        .Select(element => element.Name)
                        .Take(30)
                        .ToList();
                    return CommandResult.Fail("No drafting fill pattern named '" + patternName + "'. Available: " + string.Join(", ", available));
                }
            }
            else
            {
                pattern = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                    .FirstOrDefault(element =>
                    {
                        try
                        {
                            var fillPattern = element.GetFillPattern();
                            return fillPattern != null && fillPattern.IsSolidFill && fillPattern.Target == FillPatternTarget.Drafting;
                        }
                        catch
                        {
                            return false;
                        }
                    });
                if (pattern == null)
                    return CommandResult.Fail("This document has no solid drafting fill pattern to use; pass pattern_name of an existing drafting fill pattern.");
            }

            var source = existingTypes.FirstOrDefault();
            if (source == null)
                return CommandResult.Fail("No filled region type exists to copy; create one in Revit first.");

            FilledRegionType created = null;
            using (var tx = new Transaction(doc, "MCP: Create filled region type"))
            {
                tx.Start();
                try
                {
                    created = source.Duplicate(name) as FilledRegionType;
                    if (created == null)
                        throw new Exception("Duplicate did not return a FilledRegionType.");

                    created.ForegroundPatternId = pattern.Id;
                    created.ForegroundPatternColor = new Color((byte)r, (byte)g, (byte)b);
                    created.BackgroundPatternId = ElementId.InvalidElementId;
                    try { created.IsMasking = false; }
                    catch { /* older shells may reject the change; the copied masking setting stays */ }

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; the filled region type was not created.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail("Failed to create filled region type '" + name + "': " + ex.Message + " Nothing was created.");
                }
            }

            var foreground = created.ForegroundPatternColor;
            return CommandResult.Ok(new
            {
                type_id = RevitCompat.GetId(created.Id),
                name = created.Name,
                color = new { r = (int)foreground.Red, g = (int)foreground.Green, b = (int)foreground.Blue },
                pattern = pattern.Name,
                pattern_id = RevitCompat.GetId(pattern.Id),
                masking = created.IsMasking,
                note = "Pass type_id as filled_region_type_id to revit_create_filled_region."
            });
        }

        private static string ReadColorComponent(JObject request, string key, out int value)
        {
            value = 0;
            var token = request[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                value = key == "r" ? 255 : 0;
                return null;
            }
            if (token.Type != JTokenType.Integer)
                return key + " must be a whole number from 0 to 255.";
            value = token.Value<int>();
            if (value < 0 || value > 255)
                return key + " must be from 0 to 255; got " + value + ".";
            return null;
        }
    }
}
