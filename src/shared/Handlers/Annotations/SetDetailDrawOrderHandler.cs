using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SetDetailDrawOrderHandler : IRevitCommand
    {
        public string Name => "set_detail_draw_order";
        public string Description => "Move detail elements forward or backward in a 2D view's draw order";
        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""elementIds"", ""operation""],
  ""properties"": {
    ""view_id"": { ""type"": ""integer"" },
    ""view_name"": { ""type"": ""string"" },
    ""elementIds"": { ""type"": ""array"", ""items"": { ""type"": ""integer"" } },
    ""operation"": { ""type"": ""string"", ""enum"": [""bring_to_front"", ""send_to_back"", ""bring_forward"", ""send_backward""] }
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

            var operation = request.Value<string>("operation")?.Trim().ToLowerInvariant() ?? "";
            if (operation != "bring_to_front" && operation != "send_to_back" && operation != "bring_forward" && operation != "send_backward")
                return CommandResult.Fail("operation must be one of: bring_to_front, send_to_back, bring_forward, send_backward.");

            var idArray = request["elementIds"] as JArray;
            if (idArray == null || idArray.Count == 0)
                return CommandResult.Fail("elementIds must be a non-empty JSON array of element ids.");
            var elementIds = new List<long>();
            foreach (var token in idArray)
            {
                if (token.Type != JTokenType.Integer)
                    return CommandResult.Fail("elementIds must contain only integer element ids.");
                elementIds.Add(token.Value<long>());
            }
            foreach (var id in elementIds)
            {
                if (!RevitCompat.CanRepresentElementId(id))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(id));
            }

            var view = ViewLookup.Resolve(uidoc, request, false, out var error);
            if (view == null)
                return CommandResult.Fail(error);
            if (view.ViewType == ViewType.ThreeD || view.ViewType == ViewType.DrawingSheet || view.ViewType == ViewType.Schedule
                || view.ViewType == ViewType.ColumnSchedule || view.ViewType == ViewType.Legend
                || view.ViewType == ViewType.ProjectBrowser || view.ViewType == ViewType.SystemBrowser)
                return CommandResult.Fail("Draw order applies to detail elements in a 2D view; view '" + view.Name + "' is a " + view.ViewType + " view.");

            var ids = elementIds.Select(id => RevitCompat.ToElementId(id)).ToList();
            bool areDetails;
            try
            {
                areDetails = DetailElementOrderUtils.AreDetailElements(doc, view, ids);
            }
            catch (Exception ex)
            {
                return CommandResult.Fail("Could not read the draw order of view '" + view.Name + "': " + ex.Message);
            }
            if (!areDetails)
            {
                var offenders = new List<long>();
                foreach (var id in elementIds)
                {
                    try
                    {
                        if (!DetailElementOrderUtils.IsDetailElement(doc, view, RevitCompat.ToElementId(id)))
                            offenders.Add(id);
                    }
                    catch
                    {
                        offenders.Add(id);
                    }
                }
                return CommandResult.Fail(
                    "These ids are not detail elements of view '" + view.Name + "': " + string.Join(", ", offenders) +
                    ". Draw order applies to detail lines, text notes, filled regions and other view-specific detail elements in a 2D view. Nothing was changed.");
            }

            // Revit's detail-order utility silently does nothing unless the target view is active
            // (measured on Revit 2027.4: the transaction commits and the order stays the same), so
            // activate the view for the change and put the previous view back afterwards.
            var previousView = uidoc.ActiveView;
            var switched = previousView == null || RevitCompat.GetId(previousView.Id) != RevitCompat.GetId(view.Id);
            if (switched)
            {
                try
                {
                    uidoc.ActiveView = view;
                }
                catch (Exception ex)
                {
                    return CommandResult.Fail("Revit could not activate view '" + view.Name + "' to change its draw order: " + ex.Message + " Nothing was changed.");
                }
            }

            try
            {
                using (var tx = new Transaction(doc, "MCP: Set detail draw order"))
                {
                    tx.Start();
                    try
                    {
                        switch (operation)
                        {
                            case "bring_to_front":
                                DetailElementOrderUtils.BringToFront(doc, view, ids);
                                break;
                            case "send_to_back":
                                DetailElementOrderUtils.SendToBack(doc, view, ids);
                                break;
                            case "bring_forward":
                                DetailElementOrderUtils.BringForward(doc, view, ids);
                                break;
                            default:
                                DetailElementOrderUtils.SendBackward(doc, view, ids);
                                break;
                        }

                        var verificationError = VerifyEndPosition(doc, view, ids, operation);
                        if (verificationError != null)
                        {
                            tx.RollBack();
                            return CommandResult.Fail(verificationError);
                        }

                        if (tx.Commit() != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit the transaction; the draw order was not changed.");
                    }
                    catch (Exception ex)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return CommandResult.Fail("Failed to change the draw order in view '" + view.Name + "': " + ex.Message + " Nothing was changed.");
                    }
                }

                var order = ReadOrder(view, ids);
                return CommandResult.Ok(new
                {
                    view_id = RevitCompat.GetId(view.Id),
                    view_name = view.Name,
                    operation,
                    count = ids.Count,
                    element_ids = elementIds,
                    draw_order = order,
                    view_was_active = !switched,
                    note = "draw_order lists the requested elements from back to front: the last entry is drawn on top."
                });
            }
            finally
            {
                if (switched && previousView != null)
                {
                    try { uidoc.ActiveView = previousView; }
                    catch { /* the draw order already committed; a failed view restore must not hide that */ }
                }
            }
        }

        // A committed transaction is not proof. Ask Revit for the view-wide order and require the
        // requested ids at the end the operation promises; a silent no-op rolls the transaction back.
        // Older shells have no getter, so the check runs only where it exists.
        private static string VerifyEndPosition(Document doc, View view, IList<ElementId> ids, string operation)
        {
#if REVIT2024_OR_GREATER
            if (operation != "bring_to_front" && operation != "send_to_back")
                return null;

            var all = CollectDetailIds(doc, view, ids);
            var order = DetailElementOrderUtils.GetDrawOrderForDetails(view, new HashSet<ElementId>(all));
            if (order == null || order.Count < ids.Count)
                return null; // no usable read-back in this model; nothing to prove against

            var wanted = new HashSet<ElementId>(ids);
            var edge = operation == "bring_to_front"
                ? order.Skip(order.Count - ids.Count)
                : order.Take(ids.Count);
            if (edge.All(id => wanted.Contains(id)))
                return null;

            return "Revit accepted the " + operation + " call but read back the same draw order, so nothing was changed. " +
                   "Activate view '" + view.Name + "' and try again.";
#else
            return null;
#endif
        }

        // Every detail element of the view, plus any requested id the collector did not return, so
        // the verification list is a superset of the ids being moved.
        private static List<ElementId> CollectDetailIds(Document doc, View view, IList<ElementId> requested)
        {
            var ids = new List<ElementId>();
            try
            {
                foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                {
                    try
                    {
                        if (DetailElementOrderUtils.IsDetailElement(doc, view, element.Id))
                            ids.Add(element.Id);
                    }
                    catch { }
                }
            }
            catch { }
            foreach (var id in requested)
            {
                if (!ids.Contains(id)) ids.Add(id);
            }
            return ids;
        }

        // GetDrawOrderForDetails returns the requested elements back to front (measured on Revit
        // 2027.4: BringToFront moves an id to the end of the list).
        private static long[] ReadOrder(View view, IEnumerable<ElementId> ids)
        {
#if REVIT2024_OR_GREATER
            try
            {
                var order = DetailElementOrderUtils.GetDrawOrderForDetails(view, new HashSet<ElementId>(ids));
                return order == null ? new long[0] : order.Select(id => RevitCompat.GetId(id)).ToArray();
            }
            catch
            {
                return new long[0];
            }
#else
            // GetDrawOrderForDetails arrived in Revit 2024; older shells report no order.
            return new long[0];
#endif
        }
    }
}
