using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetViewStyleHandler : IRevitCommand
    {
        public string Name => "set_view_style";
        public string Description => "Set a view's display style, detail level and shading (shadows, sun and shadow intensity)";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""view_id"":{""type"":""integer""},""view_name"":{""type"":""string""},""display_style"":{""type"":""string"",""enum"":[""wireframe"",""hidden_line"",""shaded"",""shaded_edges"",""consistent_colors"",""realistic""]},""detail_level"":{""type"":""string"",""enum"":[""coarse"",""medium"",""fine""]},""shadows_on"":{""type"":""boolean""},""sunlight_intensity"":{""type"":""integer"",""minimum"":0,""maximum"":100},""shadow_intensity"":{""type"":""integer"",""minimum"":0,""maximum"":100}}}";

        private static readonly Dictionary<string, DisplayStyle> Styles = new Dictionary<string, DisplayStyle>(StringComparer.OrdinalIgnoreCase)
        {
            ["wireframe"] = DisplayStyle.Wireframe,
            ["hidden_line"] = DisplayStyle.HLR,
            ["shaded"] = DisplayStyle.Shading,
            ["shaded_edges"] = DisplayStyle.ShadingWithEdges,
            ["consistent_colors"] = DisplayStyle.FlatColors,
            ["realistic"] = DisplayStyle.Realistic,
        };

        private static readonly Dictionary<string, ViewDetailLevel> DetailLevels = new Dictionary<string, ViewDetailLevel>(StringComparer.OrdinalIgnoreCase)
        {
            ["coarse"] = ViewDetailLevel.Coarse,
            ["medium"] = ViewDetailLevel.Medium,
            ["fine"] = ViewDetailLevel.Fine,
        };

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var uidoc = app.ActiveUIDocument;
            var doc = uidoc?.Document;
            if (doc == null) return CommandResult.Fail("No document is open.");
            var request = JObject.Parse(string.IsNullOrWhiteSpace(paramsJson) ? "{}" : paramsJson);
            var view = ViewPresentationSupport.ResolveView(uidoc, request, false, out var error);
            if (view == null) return CommandResult.Fail(error);

            DisplayStyle? style = null;
            var styleName = request.Value<string>("display_style");
            if (!string.IsNullOrWhiteSpace(styleName))
            {
                if (!Styles.TryGetValue(styleName.Trim(), out var s))
                    return CommandResult.Fail("display_style must be one of: " + string.Join(", ", Styles.Keys));
                style = s;
            }

            ViewDetailLevel? detail = null;
            var detailName = request.Value<string>("detail_level");
            if (!string.IsNullOrWhiteSpace(detailName))
            {
                if (!DetailLevels.TryGetValue(detailName.Trim(), out var d))
                    return CommandResult.Fail("detail_level must be one of: " + string.Join(", ", DetailLevels.Keys));
                detail = d;
            }

            var shadowsOn = request.Value<bool?>("shadows_on");
            int? sunlightIntensity = null;
            int? shadowIntensity = null;
            var intensityError = ReadIntensity(request, "sunlight_intensity", out sunlightIntensity)
                                 ?? ReadIntensity(request, "shadow_intensity", out shadowIntensity);
            if (intensityError != null)
                return CommandResult.Fail(intensityError);
            var hasIntensity = sunlightIntensity.HasValue;
            var hasShadowIntensity = shadowIntensity.HasValue;

            if (!style.HasValue && !detail.HasValue && !shadowsOn.HasValue && !hasIntensity && !hasShadowIntensity)
                return CommandResult.Fail("Pass display_style, detail_level, shadows_on, sunlight_intensity, shadow_intensity, or a combination.");

            var warnings = new List<string>();
            var actualShadows = view.SunAndShadowSettings?.Visible ?? false;
            var actualSunlight = view.SunlightIntensity;
            var actualShadow = view.ShadowIntensity;

            using (var tx = new Transaction(doc, "MCP: Set view style"))
            {
                tx.Start();
                try
                {
                    if (style.HasValue) view.DisplayStyle = style.Value;
                    if (detail.HasValue) view.DetailLevel = detail.Value;
                    if (shadowsOn.HasValue)
                    {
                        var shadowSettings = view.SunAndShadowSettings;
                        if (shadowSettings == null)
                        {
                            if (tx.HasStarted()) tx.RollBack();
                            return CommandResult.Fail("View '" + view.Name + "' has no sun and shadow settings, so shadows cannot be turned on in it.");
                        }
                        shadowSettings.Visible = shadowsOn.Value;
                    }
                    if (hasIntensity) view.SunlightIntensity = sunlightIntensity.Value;
                    if (hasShadowIntensity) view.ShadowIntensity = shadowIntensity.Value;

                    actualShadows = view.SunAndShadowSettings?.Visible ?? actualShadows;
                    actualSunlight = view.SunlightIntensity;
                    actualShadow = view.ShadowIntensity;

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; the view was not changed.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    var hint = view.ViewTemplateId != ElementId.InvalidElementId ? " The view has a view template that may control these settings." : "";
                    return CommandResult.Fail("Failed to set view style on '" + view.Name + "': " + ex.Message + hint + " Nothing was changed.");
                }
            }

            if (shadowsOn.HasValue && actualShadows != shadowsOn.Value)
                warnings.Add("Revit 实际阴影开关为 " + (actualShadows ? "开" : "关") + "，请求 " + (shadowsOn.Value ? "开" : "关") + "。");
            if (hasIntensity && actualSunlight != sunlightIntensity.Value)
                warnings.Add("Revit 实际阳光强度为 " + actualSunlight + "，请求 " + sunlightIntensity.Value + "。");
            if (hasShadowIntensity && actualShadow != shadowIntensity.Value)
                warnings.Add("Revit 实际阴影强度为 " + actualShadow + "，请求 " + shadowIntensity.Value + "。");

            return CommandResult.Ok(new
            {
                view_id = RevitCompat.GetId(view.Id),
                view_name = view.Name,
                display_style = NameOf(Styles, view.DisplayStyle),
                detail_level = NameOf(DetailLevels, view.DetailLevel),
                shadows_on = actualShadows,
                sunlight_intensity = actualSunlight,
                shadow_intensity = actualShadow,
                warnings
            });
        }

        // Sun and shadow intensity are whole percentages (0-100); a boolean, text or out-of-range
        // number is answered with the accepted range instead of reaching the Revit property.
        private static string ReadIntensity(JObject request, string key, out int? value)
        {
            value = null;
            var token = request[key];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type != JTokenType.Integer)
                return key + " must be a whole number from 0 to 100.";
            var text = token.Value<int>();
            if (text < 0 || text > 100)
                return key + " must be from 0 to 100; got " + text + ".";
            value = text;
            return null;
        }

        // Report values in the same words the tool accepts, so a caller can pass them straight back.
        private static string NameOf<T>(Dictionary<string, T> names, T value)
            => names.FirstOrDefault(pair => EqualityComparer<T>.Default.Equals(pair.Value, value)).Key ?? value.ToString();
    }
}
