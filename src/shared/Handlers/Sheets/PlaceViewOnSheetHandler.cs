using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class PlaceViewOnSheetHandler : IRevitCommand
    {
        public string Name => "place_view_on_sheet";
        public string Description => "Create a sheet and place a view on it, or place a view on an existing sheet. A view already on the target sheet is moved to the requested sheet point instead of being placed again.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""viewId"":{""type"":""integer""},""sheetId"":{""type"":""integer""},""sheetNumber"":{""type"":""string""},""sheetName"":{""type"":""string""},""x_mm"":{""type"":""number""},""y_mm"":{""type"":""number""}},""required"":[""viewId""]}";

        // A move must land within this many mm of the request, or it did not hold.
        private const double MoveToleranceMm = 0.05;

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null)
                return CommandResult.Fail("No document is open.");

            var request = JObject.Parse(paramsJson);
            var viewId = request.Value<long>("viewId");
            var sheetId = request.Value<long?>("sheetId");
            var sheetNumber = request.Value<string>("sheetNumber");
            var sheetName = request.Value<string>("sheetName") ?? "MCP Generated Sheet";
            var xMm = request.Value<double?>("x_mm") ?? request.Value<double?>("xMm");
            var yMm = request.Value<double?>("y_mm") ?? request.Value<double?>("yMm");
            var pointError = SheetPointInput.Validate(xMm, yMm);
            if (pointError != null)
                return CommandResult.Fail(pointError);

            var view = doc.GetElement(RevitCompat.ToElementId(viewId)) as View;
            if (view == null)
                return CommandResult.Fail($"View with ID {viewId} not found.");

            // A sheet named by id or number is a target that may already hold the view; a sheetName
            // alone means "create one", so only an identified sheet can be an already-placed case.
            ViewSheet targetSheet = null;
            if (sheetId.HasValue)
            {
                targetSheet = doc.GetElement(RevitCompat.ToElementId(sheetId.Value)) as ViewSheet;
                if (targetSheet == null)
                    return CommandResult.Fail($"Sheet with ID {sheetId.Value} not found.");
            }
            else if (!string.IsNullOrEmpty(sheetNumber))
            {
                targetSheet = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .FirstOrDefault(s => s.SheetNumber.Equals(sheetNumber, StringComparison.OrdinalIgnoreCase));
            }

            if (targetSheet != null)
            {
                var existing = FindViewport(doc, targetSheet, view.Id);
                if (existing != null)
                    return MoveExistingViewport(doc, targetSheet, view, existing, xMm, yMm);

                // Revit keeps one placement per view; say where it already is instead of only that
                // the add was refused.
                var placedOn = FindSheetHoldingView(doc, view.Id);
                if (placedOn != null)
                    return CommandResult.Fail(
                        $"View {viewId} is already placed on sheet {placedOn.SheetNumber}. Move it with this tool by passing that sheet's id or number, or remove the viewport in Revit first.");
            }

            if (!Viewport.CanAddViewToSheet(doc, targetSheet?.Id ?? ElementId.InvalidElementId, view.Id))
            {
                if (targetSheet != null)
                    return CommandResult.Fail("Cannot add this view to the specified sheet (may already be placed).");
            }

            using (var tx = new Transaction(doc, "MCP: Place view on sheet"))
            {
                tx.Start();
                try
                {
                    ViewSheet sheet = targetSheet;

                    if (sheet == null)
                    {
                        // Find a titleblock
                        var titleBlock = new FilteredElementCollector(doc)
                            .OfCategory(BuiltInCategory.OST_TitleBlocks)
                            .WhereElementIsElementType()
                            .FirstElement() as FamilySymbol;

                        var titleBlockId = titleBlock?.Id ?? ElementId.InvalidElementId;
                        sheet = ViewSheet.Create(doc, titleBlockId);

                        if (!string.IsNullOrEmpty(sheetNumber))
                            sheet.SheetNumber = sheetNumber;
                        sheet.Name = sheetName;
                    }

                    // The requested point, else the fixed default point (1.0, 0.75) ft = (304.8, 228.6) mm.
                    var requested = xMm.HasValue;
                    var center = requested ? new XYZ(xMm.Value / 304.8, yMm.Value / 304.8, 0) : new XYZ(1.0, 0.75, 0);
                    var basis = requested ? "requested" : "default_point";
                    var viewport = Viewport.Create(doc, sheet.Id, view.Id, center);

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");
                    var placed = viewport.GetBoxCenter();
                    return CommandResult.Ok(new
                    {
                        sheetId = RevitCompat.GetId(sheet.Id),
                        sheetNumber = sheet.SheetNumber,
                        sheetName = sheet.Name,
                        viewportId = RevitCompat.GetId(viewport.Id),
                        viewId = RevitCompat.GetId(view.Id),
                        viewName = view.Name,
                        center = new { u = Math.Round(placed.X * 304.8, 1), v = Math.Round(placed.Y * 304.8, 1) },
                        placement = basis
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Failed: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Moves an already-placed viewport to the requested sheet point and reports the centre before and
        /// after. Revit can put a viewport back at regeneration (a pinned viewport, or a saved position),
        /// so the committed transaction is not trusted: the read-back decides, as align_viewports does.
        /// </summary>
        private static CommandResult MoveExistingViewport(
            Document doc, ViewSheet sheet, View view, Viewport viewport, double? xMm, double? yMm)
        {
            var viewportId = RevitCompat.GetId(viewport.Id);
            var before = viewport.GetBoxCenter();
            var beforeDto = new { u = Math.Round(before.X * 304.8, 1), v = Math.Round(before.Y * 304.8, 1) };

            if (viewport.Pinned)
                return CommandResult.Fail(
                    $"Viewport {viewportId} for view {RevitCompat.GetId(view.Id)} is pinned on sheet {sheet.SheetNumber}, so it cannot be moved. " +
                    "Unpin it in Revit (or set its Pinned property to false), then call this tool again. Nothing was changed.");

            // No coordinates: the view is already where the caller wanted it, so nothing to do.
            if (!xMm.HasValue)
                return CommandResult.Ok(new
                {
                    sheetId = RevitCompat.GetId(sheet.Id),
                    sheetNumber = sheet.SheetNumber,
                    sheetName = sheet.Name,
                    viewportId,
                    viewId = RevitCompat.GetId(view.Id),
                    viewName = view.Name,
                    center = beforeDto,
                    placement = "already_placed",
                    moved = false,
                    before_sheet_mm = beforeDto,
                    after_sheet_mm = beforeDto,
                    note = "The view is already on this sheet. Pass xMm and yMm to move its viewport."
                });

            var target = new XYZ(xMm.Value / 304.8, yMm.Value / 304.8, before.Z);
            using (var tx = new Transaction(doc, "MCP: Move viewport"))
            {
                tx.Start();
                try
                {
                    viewport.SetBoxCenter(target);
                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; the viewport was not moved.");
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Fail($"Could not move viewport {viewportId}; nothing was changed: {ex.Message}");
                }
            }

            var after = viewport.GetBoxCenter();
            var afterDto = new { u = Math.Round(after.X * 304.8, 1), v = Math.Round(after.Y * 304.8, 1) };
            var errorMm = Math.Max(Math.Abs(after.X - target.X), Math.Abs(after.Y - target.Y)) * 304.8;
            if (errorMm > MoveToleranceMm)
                return CommandResult.Fail(
                    $"Revit did not keep the move: viewport {viewportId} was asked for ({Math.Round(xMm.Value, 1)}, {Math.Round(yMm.Value, 1)}) mm " +
                    $"but reads back at ({afterDto.u}, {afterDto.v}) mm (error {Math.Round(errorMm, 2)} mm). " +
                    "A saved position or another add-in may be re-positioning it; check the sheet and clear the saved position in Revit.");

            return CommandResult.Ok(new
            {
                sheetId = RevitCompat.GetId(sheet.Id),
                sheetNumber = sheet.SheetNumber,
                sheetName = sheet.Name,
                viewportId,
                viewId = RevitCompat.GetId(view.Id),
                viewName = view.Name,
                center = afterDto,
                placement = "moved",
                moved = true,
                before_sheet_mm = beforeDto,
                after_sheet_mm = afterDto,
                requested_sheet_mm = new { u = Math.Round(xMm.Value, 1), v = Math.Round(yMm.Value, 1) },
                position_error_mm = Math.Round(errorMm, 3),
                note = "The move is one Revit Undo step. Verify with revit_get_viewport_geometry; visible_rect_sheet_mm shifts by the same amount."
            });
        }

        private static Viewport FindViewport(Document doc, ViewSheet sheet, ElementId viewId)
        {
            foreach (var id in sheet.GetAllViewports())
                if (doc.GetElement(id) is Viewport vp && vp.ViewId == viewId)
                    return vp;
            return null;
        }

        private static ViewSheet FindSheetHoldingView(Document doc, ElementId viewId)
        {
            foreach (var vp in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
                if (vp.ViewId == viewId)
                    return doc.GetElement(vp.SheetId) as ViewSheet;
            return null;
        }
    }
}
