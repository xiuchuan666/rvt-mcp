using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    /// <summary>Resolves the view a tool request names: view_id, view_name, or the active view.</summary>
    internal static class ViewLookup
    {
        public static View Resolve(UIDocument uidoc, JObject request, bool threeDOnly, out string error)
        {
            error = null;
            var doc = uidoc.Document;
            var id = request.Value<long?>("view_id");
            var name = request.Value<string>("view_name");
            View view;
            if (id.HasValue)
            {
                view = doc.GetElement(RevitCompat.ToElementId(id.Value)) as View;
                if (view == null) error = "No view with id " + id.Value + ".";
            }
            else if (!string.IsNullOrWhiteSpace(name))
            {
                var candidates = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .Where(v => !v.IsTemplate && (!threeDOnly || v is View3D))
                    .ToList();
                view = candidates.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.Ordinal))
                    ?? candidates.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
                if (view == null)
                    error = "No " + (threeDOnly ? "3D view" : "view") + " named '" + name + "'. Available: "
                        + string.Join(", ", candidates.Select(v => v.Name).Take(30));
            }
            else
            {
                view = uidoc.ActiveView;
                if (view == null) error = "No active view; pass view_id or view_name.";
            }

            if (view != null && view.IsTemplate)
            {
                error = "View '" + view.Name + "' is a template.";
                view = null;
            }
            return view;
        }
    }
}
