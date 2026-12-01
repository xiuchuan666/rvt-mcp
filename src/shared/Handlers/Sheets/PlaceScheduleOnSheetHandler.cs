using System;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class PlaceScheduleOnSheetHandler : IRevitCommand
    {
        // A move must land within this many mm of the request, or it did not hold.
        private const double MoveToleranceMm = 0.05;

        public string Name => "place_schedule_on_sheet";
        public string Description => "Place a schedule on a sheet using sheet paper coordinates in millimeters, or move it when it is already there";

        public string ParametersSchema => @"{
  ""type"": ""object"",
  ""required"": [""x_mm"", ""y_mm""],
  ""properties"": {
    ""sheet_id"": { ""type"": ""integer"" },
    ""sheet_number"": { ""type"": ""string"" },
    ""schedule_id"": { ""type"": ""integer"" },
    ""schedule_name"": { ""type"": ""string"" },
    ""segmentIndex"": { ""type"": ""integer"", ""default"": 0, ""description"": ""Which split segment to place. 0 when the schedule is not split."" },
    ""x_mm"": { ""type"": ""number"" },
    ""y_mm"": { ""type"": ""number"" }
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
                request = string.IsNullOrWhiteSpace(paramsJson) ? new JObject() : JObject.Parse(paramsJson);
            }
            catch (Exception ex)
            {
                return CommandResult.Fail($"Parameters must be a JSON object: {ex.Message}");
            }

            var sheetId = request.Value<long?>("sheet_id") ?? request.Value<long?>("sheetId");
            var sheetNumber = request.Value<string>("sheet_number") ?? request.Value<string>("sheetNumber") ?? "";
            var scheduleId = request.Value<long?>("schedule_id") ?? request.Value<long?>("scheduleId");
            var scheduleName = request.Value<string>("schedule_name") ?? request.Value<string>("scheduleName") ?? "";
            var xMm = request.Value<double?>("x_mm") ?? request.Value<double?>("xMm");
            var yMm = request.Value<double?>("y_mm") ?? request.Value<double?>("yMm");

            var segmentIndexToken = request["segmentIndex"] ?? request["segment_index"];
            var segmentIndex = 0;
            if (segmentIndexToken != null && segmentIndexToken.Type != JTokenType.Null)
            {
                if (segmentIndexToken.Type != JTokenType.Integer)
                    return CommandResult.Fail("segmentIndex must be an integer.");

                try { segmentIndex = segmentIndexToken.Value<int>(); }
                catch { return CommandResult.Fail("segmentIndex must be an integer."); }
            }

            if (!xMm.HasValue || !yMm.HasValue)
                return CommandResult.Fail("x_mm and y_mm coordinates are required.");

            if (double.IsNaN(xMm.Value) || double.IsInfinity(xMm.Value) || double.IsNaN(yMm.Value) || double.IsInfinity(yMm.Value))
                return CommandResult.Fail("x_mm and y_mm must be finite numbers.");

            // Resolve sheet
            ViewSheet sheet = null;
            if (sheetId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(sheetId.Value))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(sheetId.Value));

                sheet = doc.GetElement(RevitCompat.ToElementId(sheetId.Value)) as ViewSheet;
            }
            else if (!string.IsNullOrEmpty(sheetNumber))
            {
                sheet = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .FirstOrDefault(s => s.SheetNumber.Equals(sheetNumber, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                sheet = doc.ActiveView as ViewSheet;
            }

            if (sheet == null)
                return CommandResult.Fail("Sheet could not be resolved. Provide valid sheet_id, sheet_number, or ensure active view is a sheet.");

            if (sheet.IsPlaceholder)
                return CommandResult.Fail("Cannot place a schedule on a placeholder sheet.");

            // Resolve schedule
            ViewSchedule schedule = null;
            if (scheduleId.HasValue)
            {
                if (!RevitCompat.CanRepresentElementId(scheduleId.Value))
                    return CommandResult.Fail(RevitCompat.ElementIdRangeError(scheduleId.Value));

                schedule = doc.GetElement(RevitCompat.ToElementId(scheduleId.Value)) as ViewSchedule;
            }
            else if (!string.IsNullOrEmpty(scheduleName))
            {
                schedule = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSchedule))
                    .Cast<ViewSchedule>()
                    .FirstOrDefault(vs => vs.Name.Equals(scheduleName, StringComparison.OrdinalIgnoreCase));
            }

            if (schedule == null)
                return CommandResult.Fail("Schedule could not be resolved. Provide valid schedule_id or schedule_name.");

            // Reject schedule templates, titleblock revision schedules, and internal keynote schedules
            if (schedule.IsTemplate)
                return CommandResult.Fail("Cannot place a schedule template on a sheet.");

            try
            {
                if (schedule.Definition != null)
                {
                    long catId = RevitCompat.GetId(schedule.Definition.CategoryId);
                    if (catId == (long)BuiltInCategory.OST_Revisions)
                        return CommandResult.Fail("Cannot place a titleblock revision schedule directly on a sheet.");
                    if (catId == (long)BuiltInCategory.OST_KeynoteTags)
                        return CommandResult.Fail("Cannot place a keynote legend directly on a sheet.");
                }
            }
            catch { }

            int segmentCount;
            try { segmentCount = schedule.GetSegmentCount(); }
            catch { segmentCount = 1; }
            if (segmentCount < 1) segmentCount = 1;

            var segmentError = ScheduleLayoutContract.ValidateSegmentIndex(segmentIndex, segmentCount);
            if (segmentError != null)
                return CommandResult.Fail(segmentError);

            var point = new XYZ(xMm.Value / 304.8, yMm.Value / 304.8, 0);

            // An unsplit schedule is the whole schedule, which Revit stores as segment -1; passing 0
            // to ScheduleSheetInstance.Create on an unsplit schedule throws "not a valid segment
            // index". The response still reports 0, the index a caller can pass back.
            var effectiveSegmentIndex = segmentCount == 1 ? -1 : segmentIndex;
            var reportedSegmentIndex = segmentCount == 1 ? 0 : segmentIndex;

            using (var tx = new Transaction(doc, "RvtMcp: place schedule on sheet"))
            {
                tx.Start();
                try
                {
                    var existing = FindExistingInstance(doc, sheet, schedule, effectiveSegmentIndex);
                    if (existing != null)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return MoveExistingInstance(doc, sheet, schedule, existing, reportedSegmentIndex, segmentCount, xMm.Value, yMm.Value);
                    }

                    var instance = ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, point, effectiveSegmentIndex);
                    if (instance == null)
                        throw new Exception("ScheduleSheetInstance.Create returned null.");

                    if (tx.Commit() != TransactionStatus.Committed)
                        return CommandResult.Fail("Revit did not commit the transaction; model changes were not confirmed.");

                    return CommandResult.Ok(new
                    {
                        placed = true,
                        already_present = false,
                        sheet_id = RevitCompat.GetId(sheet.Id),
                        sheet_number = sheet.SheetNumber,
                        schedule_id = RevitCompat.GetId(schedule.Id),
                        schedule_name = schedule.Name,
                        schedule_instance_id = RevitCompat.GetId(instance.Id),
                        segmentIndex = reportedSegmentIndex,
                        segmentCount,
                        point = new { x_mm = xMm.Value, y_mm = yMm.Value },
                        error = (string)null
                    });
                }
                catch (Exception ex)
                {
                    if (tx.HasStarted()) tx.RollBack();
                    return CommandResult.Ok(new
                    {
                        placed = false,
                        already_present = false,
                        segmentIndex = reportedSegmentIndex,
                        segmentCount,
                        error = ex.Message
                    });
                }
            }
        }

        /// <summary>
        /// Moves an already-placed schedule segment to the requested sheet point and reports the point
        /// before and after. The committed transaction is not trusted: the read-back decides, as
        /// place_view_on_sheet does for a viewport.
        /// </summary>
        private static CommandResult MoveExistingInstance(
            Document doc, ViewSheet sheet, ViewSchedule schedule, ScheduleSheetInstance instance,
            int reportedSegmentIndex, int segmentCount, double xMm, double yMm)
        {
            var instanceId = RevitCompat.GetId(instance.Id);
            var target = new XYZ(xMm / 304.8, yMm / 304.8, 0);

            XYZ before;
            try
            {
                before = instance.Point;
            }
            catch (Exception ex)
            {
                return CommandResult.Fail("Could not read placed schedule instance " + instanceId + ": " + ex.Message);
            }

            var beforeMm = new { x_mm = Math.Round(before.X * 304.8, 1), y_mm = Math.Round(before.Y * 304.8, 1) };
            var requestedMm = new { x_mm = Math.Round(xMm, 1), y_mm = Math.Round(yMm, 1) };
            var errorMm = Math.Max(Math.Abs(before.X - target.X), Math.Abs(before.Y - target.Y)) * 304.8;

            if (errorMm > MoveToleranceMm)
            {
                using (var tx = new Transaction(doc, "MCP: Move schedule on sheet"))
                {
                    tx.Start();
                    try
                    {
                        instance.Point = target;
                        if (tx.Commit() != TransactionStatus.Committed)
                            return CommandResult.Fail("Revit did not commit the transaction; the schedule was not moved.");
                    }
                    catch (Exception ex)
                    {
                        if (tx.HasStarted()) tx.RollBack();
                        return CommandResult.Fail("Could not move schedule instance " + instanceId + "; nothing was changed: " + ex.Message);
                    }
                }

                XYZ after;
                try
                {
                    after = instance.Point;
                }
                catch (Exception ex)
                {
                    return CommandResult.Fail("Revit moved schedule instance " + instanceId + " but its new point could not be read back: " + ex.Message);
                }

                var afterMm = new { x_mm = Math.Round(after.X * 304.8, 1), y_mm = Math.Round(after.Y * 304.8, 1) };
                var afterErrorMm = Math.Max(Math.Abs(after.X - target.X), Math.Abs(after.Y - target.Y)) * 304.8;
                if (afterErrorMm > MoveToleranceMm)
                    return CommandResult.Fail(
                        "Revit did not keep the move: schedule instance " + instanceId + " was asked for (" +
                        requestedMm.x_mm + ", " + requestedMm.y_mm + ") mm but reads back at (" +
                        afterMm.x_mm + ", " + afterMm.y_mm + ") mm. Check the sheet and try again.");

                return CommandResult.Ok(new
                {
                    placed = false,
                    already_present = true,
                    moved = true,
                    placement = "moved",
                    sheet_id = RevitCompat.GetId(sheet.Id),
                    sheet_number = sheet.SheetNumber,
                    schedule_id = RevitCompat.GetId(schedule.Id),
                    schedule_name = schedule.Name,
                    schedule_instance_id = instanceId,
                    segmentIndex = reportedSegmentIndex,
                    segmentCount,
                    point = afterMm,
                    before_point_mm = beforeMm,
                    requested_point_mm = requestedMm,
                    position_error_mm = Math.Round(afterErrorMm, 3),
                    error = (string)null,
                    note = "The move is one Revit Undo step."
                });
            }

            return CommandResult.Ok(new
            {
                placed = false,
                already_present = true,
                moved = false,
                placement = "already_placed",
                sheet_id = RevitCompat.GetId(sheet.Id),
                sheet_number = sheet.SheetNumber,
                schedule_id = RevitCompat.GetId(schedule.Id),
                schedule_name = schedule.Name,
                schedule_instance_id = instanceId,
                segmentIndex = reportedSegmentIndex,
                segmentCount,
                point = beforeMm,
                before_point_mm = beforeMm,
                requested_point_mm = requestedMm,
                error = (string)null,
                note = "The schedule segment is already at the requested sheet point."
            });
        }

        /// <summary>
        /// The instance already showing this schedule's segment on this sheet, if any. Segment 0 and
        /// -1 both mean "the whole, unsplit schedule", so they are treated as the same segment.
        /// </summary>
        private static ScheduleSheetInstance FindExistingInstance(Document doc, ViewSheet sheet, ViewSchedule schedule, int segmentIndex)
        {
            var wanted = segmentIndex <= 0 ? 0 : segmentIndex;
            return new FilteredElementCollector(doc, sheet.Id)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .FirstOrDefault(instance =>
                {
                    try
                    {
                        if (instance.IsTitleblockRevisionSchedule) return false;
                        if (RevitCompat.GetId(instance.ScheduleId) != RevitCompat.GetId(schedule.Id)) return false;
                        var existingIndex = instance.SegmentIndex;
                        if (existingIndex < 0) existingIndex = 0;
                        return existingIndex == wanted;
                    }
                    catch
                    {
                        return false;
                    }
                });
        }
    }
}
