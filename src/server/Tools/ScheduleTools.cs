using System.Collections.Generic;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    [McpServerToolType, Toolset("schedule")]
    public class ScheduleTools
    {
        [McpServerTool(Name = "revit_list_schedules", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("List all schedules in the project. Optional filters: categoryFilter (case-insensitive substring on resolved category name), namePattern (case-insensitive substring on schedule name).")]
        public static async Task<string> ListSchedules(string categoryFilter = "", string namePattern = "")
            => await ToolGateway.CallAsync("list_schedules", new { categoryFilter, namePattern });

        [McpServerTool(Name = "revit_get_schedule_definition", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Get a schedule's fields, filters, sort/group and settings. Each field includes its actual sheet columnWidth in millimeters. Identify by scheduleId or scheduleName.")]
        public static async Task<string> GetScheduleDefinition(long? scheduleId = null, string scheduleName = "")
            => await ToolGateway.CallAsync("get_schedule_definition", new { scheduleId, scheduleName });

        [McpServerTool(Name = "revit_get_schedule_data", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Get the rendered tabular content of a schedule (header row + body rows) with pagination. Optional cell metadata (cell type + merged cells).")]
        public static async Task<string> GetScheduleData(long? scheduleId = null, string scheduleName = "", int startRow = 0, int maxRows = 200, bool includeCellMeta = false)
            => await ToolGateway.CallAsync("get_schedule_data", new { scheduleId, scheduleName, startRow, maxRows, includeCellMeta });

        [McpServerTool(Name = "revit_get_schedule_formulas", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Extract calculated (formula/percentage) and combined-parameter fields from a schedule. Revit's public API does not expose calculated-field formula text, so those fields report formulaTextAvailable=false with their operands where known (percentage fields report percentageOfFieldName/percentageByFieldName); combined fields return full segments. Read-only auditing, not authoring.")]
        public static async Task<string> GetScheduleFormulas(long? scheduleId = null, string scheduleName = "")
            => await ToolGateway.CallAsync("get_schedule_formulas", new { scheduleId, scheduleName });

        [McpServerTool(Name = "revit_get_schedulable_fields", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("List parameters that can still be added to a schedule, using the document's localized display names. Call before revit_add_schedule_field to discover valid parameter names.")]
        public static async Task<string> GetSchedulableFields(long? scheduleId = null, string scheduleName = "", string[] kindFilter = null)
            => await ToolGateway.CallAsync("get_schedulable_fields", new { scheduleId, scheduleName, kindFilter });

        [McpServerTool(Name = "revit_find_schedule_elements", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Find Revit elements aggregated by a schedule (using FilteredElementCollector scoped to the schedule's id). Returns count grouped by category and per-element {id, name, category, typeName}. Optional includeParameters returns each element's visible parameters with unit-corrected values.")]
        public static async Task<string> FindScheduleElements(long? scheduleId = null, string scheduleName = "", bool groupByCategory = true, bool includeParameters = false, int limit = 500)
            => await ToolGateway.CallAsync("find_schedule_elements", new { scheduleId, scheduleName, groupByCategory, includeParameters, limit });

        [McpServerTool(Name = "revit_create_schedule", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Create a new schedule from a declarative spec. category, parameterName, fieldName and phase use the document's actual Revit display names (localized UI names, not hard-coded English). Supports parameter and combined fields in one transaction, with optional filters, sort/group and isItemized. A type='formula' field is rejected: the Revit API cannot create calculated fields. Example in a Chinese document: category='墙', parameterName='族与类型'.")]
        public static async Task<string> CreateSchedule(string category, string name,
            [System.ComponentModel.Description("JSON array of field objects; parameterName must be the document's actual localized display name. Chinese example: [{\"parameterName\":\"族与类型\"},{\"parameterName\":\"长度\"}]. English example: [{\"parameterName\":\"Family and Type\"},{\"parameterName\":\"Length\"}].")] string fields,
            [System.ComponentModel.Description("JSON array of {fieldName,operator,value}; the field must be in fields. ElementId fields such as Level accept names or numeric IDs.")] string filters = null,
            [System.ComponentModel.Description("JSON array of {fieldName,ascending}; ascending is boolean. order/sortOrder also accept Ascending or Descending; conflicting values are rejected.")] string sortGroup = null,
            bool isItemized = true,
            [System.ComponentModel.Description("Phase name or element ID. Defaults to the active view phase; if unavailable, specify it explicitly.")] string phase = "")
            => await ToolGateway.CallWithParamsAsync("create_schedule", () =>
            {
                var parsedFields = JArray.Parse(fields);
                var parsedFilters = string.IsNullOrWhiteSpace(filters) ? null : JArray.Parse(filters);
                var parsedSortGroup = string.IsNullOrWhiteSpace(sortGroup) ? null : JArray.Parse(sortGroup);
                return new { category, name, fields = parsedFields, filters = parsedFilters, sortGroup = parsedSortGroup, isItemized, phase };
            });

        [McpServerTool(Name = "revit_add_schedule_field", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Add one new field to an existing schedule. Call revit_get_schedulable_fields first and use its actual parameterName (localized to the Revit document, e.g. '注释' in Chinese). Supports type 'parameter' and 'combined' (segments reference schedulable parameter names or IDs; a combined field needs at least two segments — Revit rejects single-segment lists); type 'formula' is rejected because the Revit API cannot create calculated fields. Optional insertIndex, columnHeading, hidden, columnWidth (mm; the response returns the width Revit retained).")]
        public static async Task<string> AddScheduleField(string field, long? scheduleId = null, string scheduleName = "", int? insertIndex = null, string columnHeading = "", bool hidden = false, double? columnWidth = null)
            => await ToolGateway.CallWithParamsAsync("add_schedule_field", () =>
            {
                var parsedField = JObject.Parse(field);
                return new { scheduleId, scheduleName, field = parsedField, insertIndex, columnHeading, hidden, columnWidth };
            });

        [McpServerTool(Name = "revit_update_schedule_field", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Modify schedule field properties; restore them with Revit Undo. Supports localized columnHeading, hidden, columnWidth (mm; returns the width Revit retained), alignment, heading orientation, combinedParameters (only on a combined field; at least two segments — Revit rejects single-segment lists), isTotal (Totals/Standard) and displayType. isPercentage is read-only from FieldType. The 'formula' change key is rejected: the Revit API exposes no formula-text setter. Cannot change the underlying parameter; delete the field in the Revit schedule field editor, then revit_add_schedule_field. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> UpdateScheduleField(
            [System.ComponentModel.Description("JSON object identifying a field, e.g. {\"fieldName\":\"注释\"} in a Chinese document or {\"fieldIndex\":3}; fieldName is localized. Not a plain name or number.")] string fieldRef,
            [System.ComponentModel.Description("JSON object of changes, e.g. {\"hidden\":true}.")] string changes,
            long? scheduleId = null, string scheduleName = "")
            => await ToolGateway.CallWithParamsAsync("update_schedule_field", () =>
            {
                var parsedFieldRef = JObject.Parse(fieldRef);
                var parsedChanges = JObject.Parse(changes);
                return new { scheduleId, scheduleName, fieldRef = parsedFieldRef, changes = parsedChanges };
            });

        [McpServerTool(Name = "revit_apply_schedule_filter_sort", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Replace schedule filters and settings; restore them with Revit Undo. Partially update a schedule's filters, sort/group, and settings. filters/sortGroup replace only when supplied; omitted sections are preserved. filters and sortGroup accept a JSON array either as a real array or as JSON text; settings accepts a JSON object either way. A wrong shape returns {\"success\":false,\"error\":...}. Call revit_survey_change_impact first and read back the result.")]
        public static async Task<string> ApplyScheduleFilterSort(long? scheduleId = null, string scheduleName = "",
            [System.ComponentModel.Description("JSON array of filter objects, e.g. [{\"fieldName\":\"Level\",\"operator\":\"equals\",\"value\":\"Level 1\"}]. Accepts a JSON array or the same array as JSON text.")] object filters = null,
            [System.ComponentModel.Description("JSON array of sort/group objects, e.g. [{\"fieldName\":\"Number\",\"ascending\":false}]. Accepts a JSON array or the same array as JSON text.")] object sortGroup = null,
            [System.ComponentModel.Description("JSON object of schedule settings, e.g. {\"showTitle\":true}. Accepts a JSON object or the same object as JSON text.")] object settings = null)
        {
            if (!JsonShape.TryGetArray(filters, "filters", out var parsedFilters, out var filtersError))
                return ToolGateway.Reject(filtersError);
            if (!JsonShape.TryGetArray(sortGroup, "sortGroup", out var parsedSortGroup, out var sortError))
                return ToolGateway.Reject(sortError);
            if (!JsonShape.TryGetObject(settings, "settings", out var parsedSettings, out var settingsError))
                return ToolGateway.Reject(settingsError);

            return await ToolGateway.CallAsync("apply_schedule_filter_sort",
                new { scheduleId, scheduleName, filters = parsedFilters, sortGroup = parsedSortGroup, settings = parsedSettings });
        }

        [McpServerTool(Name = "revit_set_schedule_appearance", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false), System.ComponentModel.Description("Set how a schedule prints: body rowHeightMm (Revit 2024+), bodyTextSizeMm, headerTextSizeMm and titleTextSizeMm (each finds or creates a TextNoteType at that size), and columnWidths keyed by the schedule's actual field names in mm, e.g. {\"Mark\":74} (a JSON object or the same object as JSON text). Sizes are JSON numbers; numeric text such as \"6\" is rejected with a readable error. Every value is read back before the call reports success: rowHeightMm is the height Revit actually renders, which can exceed the request when the text needs more room, and rowHeightRequestedMm echoes the request. Changes are model edits; restore the previous values with Revit Undo.")]
        public static async Task<string> SetScheduleAppearance(
            long? scheduleId = null, string scheduleName = "",
            [System.ComponentModel.Description("Body row height in mm. A JSON number, not numeric text. Revit 2024+ only; the response reports the rendered height, which may be larger than the request.")] object rowHeightMm = null,
            [System.ComponentModel.Description("Body text size in mm. A JSON number, not numeric text.")] object bodyTextSizeMm = null,
            [System.ComponentModel.Description("Column header text size in mm. A JSON number, not numeric text.")] object headerTextSizeMm = null,
            [System.ComponentModel.Description("Schedule title text size in mm. A JSON number, not numeric text.")] object titleTextSizeMm = null,
            [System.ComponentModel.Description("JSON object of schedule field name to width in millimeters, e.g. {\"Mark\":74,\"Volume\":40}. Accepts a JSON object or the same object as JSON text. Field names are the schedule's own (localized) column names; an unknown name fails the whole call and lists the available fields.")] object columnWidths = null)
        {
            if (!JsonShape.TryGetNumber(rowHeightMm, "rowHeightMm", out var parsedRowHeight, out var rowHeightError))
                return ToolGateway.Reject(rowHeightError);
            if (!JsonShape.TryGetNumber(bodyTextSizeMm, "bodyTextSizeMm", out var parsedBodyText, out var bodyTextError))
                return ToolGateway.Reject(bodyTextError);
            if (!JsonShape.TryGetNumber(headerTextSizeMm, "headerTextSizeMm", out var parsedHeaderText, out var headerTextError))
                return ToolGateway.Reject(headerTextError);
            if (!JsonShape.TryGetNumber(titleTextSizeMm, "titleTextSizeMm", out var parsedTitleText, out var titleTextError))
                return ToolGateway.Reject(titleTextError);
            if (!JsonShape.TryGetObject(columnWidths, "columnWidths", out var parsedColumnWidths, out var columnWidthsError))
                return ToolGateway.Reject(columnWidthsError);

            return await ToolGateway.CallAsync("set_schedule_appearance", new
            {
                scheduleId,
                scheduleName,
                rowHeightMm = parsedRowHeight,
                bodyTextSizeMm = parsedBodyText,
                headerTextSizeMm = parsedHeaderText,
                titleTextSizeMm = parsedTitleText,
                columnWidths = parsedColumnWidths
            });
        }

        [McpServerTool(Name = "revit_split_schedule", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), System.ComponentModel.Description("Split one schedule across sheets by rendered data rows: pass rowCounts (per-segment row counts that add up to the number of rows the schedule renders — Revit's table also holds a non-printing header row and blank row, which do not count), or rowsPerSegment + segmentCount (the last segment takes the remainder), or merge=true to merge every segment back into one. rowCounts is a JSON array of integers (not JSON text); the counts are JSON numbers, not numeric text. A wrong shape returns {\"success\":false,\"error\":...}. Returns each segment's row count and on-sheet height in mm, computed from the height Revit actually renders for each row; with merge=true the single segment reports every rendered row. Place a segment with revit_place_schedule_on_sheet. Splitting and merging are model edits; Revit Undo restores the previous layout.")]
        public static async Task<string> SplitSchedule(long? scheduleId = null, string scheduleName = "",
            [System.ComponentModel.Description("Per-segment rendered row counts, e.g. [12,12,8]. Must sum to the number of rows the schedule renders. Cannot be combined with rowsPerSegment/segmentCount. A JSON array of integers, not a string.")] object rowCounts = null,
            [System.ComponentModel.Description("Rows in each segment except the last. A JSON integer, not numeric text.")] object rowsPerSegment = null,
            [System.ComponentModel.Description("How many segments to create (at least 2). A JSON integer, not numeric text.")] object segmentCount = null,
            [System.ComponentModel.Description("true merges every segment back into one. A JSON boolean, not the text \"true\".")] object merge = null)
        {
            if (!JsonShape.TryGetArray(rowCounts, "rowCounts", out var parsedRowCounts, out var rowCountsError, acceptJsonString: false))
                return ToolGateway.Reject(rowCountsError);

            var counts = new List<int>();
            if (parsedRowCounts != null)
            {
                for (var i = 0; i < parsedRowCounts.Count; i++)
                {
                    if (!JsonShape.TryGetInteger(parsedRowCounts[i], "rowCounts[" + i + "]", out var count, out var countError))
                        return ToolGateway.Reject(countError);
                    counts.Add(count!.Value);
                }
            }

            if (!JsonShape.TryGetInteger(rowsPerSegment, "rowsPerSegment", out var parsedRowsPerSegment, out var rowsPerSegmentError))
                return ToolGateway.Reject(rowsPerSegmentError);
            if (!JsonShape.TryGetInteger(segmentCount, "segmentCount", out var parsedSegmentCount, out var segmentCountError))
                return ToolGateway.Reject(segmentCountError);
            if (!JsonShape.TryGetBoolean(merge, "merge", out var parsedMerge, out var mergeError))
                return ToolGateway.Reject(mergeError);

            return await ToolGateway.CallAsync("split_schedule", new
            {
                scheduleId,
                scheduleName,
                rowCounts = parsedRowCounts == null ? null : counts.ToArray(),
                rowsPerSegment = parsedRowsPerSegment,
                segmentCount = parsedSegmentCount,
                merge = parsedMerge ?? false
            });
        }
    }
}
