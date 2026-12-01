using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using ModelContextProtocol.Server;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    public class ScheduleToolShellTests
    {
        [Fact]
        public async Task Create_schedule_forwards_explicit_phase()
        {
            var sent = await Capture.Send(() => ScheduleTools.CreateSchedule("Rooms", "Room schedule", "[]", phase: "Working Drawings"));
            Assert.Equal("Working Drawings", sent.Json().Value<string>("phase"));
        }
        private static readonly string[] ScheduleToolsInClass =
        {
            "revit_add_schedule_field",
            "revit_apply_schedule_filter_sort",
            "revit_create_schedule",
            "revit_find_schedule_elements",
            "revit_get_schedulable_fields",
            "revit_get_schedule_data",
            "revit_get_schedule_definition",
            "revit_get_schedule_formulas",
            "revit_list_schedules",
            "revit_set_schedule_appearance",
            "revit_split_schedule",
            "revit_update_schedule_field"
        };

        [Fact]
        public void Every_schedule_tool_is_listed_for_a_shell_case()
        {
            var declared = typeof(ScheduleTools)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
                .Where(name => name != null)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(ScheduleToolsInClass, declared);
        }

        [Fact]
        public async Task List_schedules_sends_filters()
        {
            var sent = await Capture.Send(() => ScheduleTools.ListSchedules("Walls", "Takeoff"));

            Assert.Equal("list_schedules", sent.Command);
            var json = sent.Json();
            Assert.Equal("Walls", json.Value<string>("categoryFilter"));
            Assert.Equal("Takeoff", json.Value<string>("namePattern"));
        }

        [Fact]
        public async Task Get_schedule_definition_sends_id_and_name()
        {
            var sent = await Capture.Send(() => ScheduleTools.GetScheduleDefinition(42, "S"));

            Assert.Equal("get_schedule_definition", sent.Command);
            var json = sent.Json();
            Assert.Equal(42, json.Value<long>("scheduleId"));
            Assert.Equal("S", json.Value<string>("scheduleName"));
        }

        [Fact]
        public async Task Get_schedule_data_sends_pagination()
        {
            var sent = await Capture.Send(() => ScheduleTools.GetScheduleData(7, "", 5, 25, true));

            Assert.Equal("get_schedule_data", sent.Command);
            var json = sent.Json();
            Assert.Equal(7, json.Value<long>("scheduleId"));
            Assert.Equal(5, json.Value<int>("startRow"));
            Assert.Equal(25, json.Value<int>("maxRows"));
            Assert.True(json.Value<bool>("includeCellMeta"));
        }

        [Fact]
        public async Task Get_schedule_formulas_sends_selector()
        {
            var sent = await Capture.Send(() => ScheduleTools.GetScheduleFormulas(null, "Rebar"));

            Assert.Equal("get_schedule_formulas", sent.Command);
            var json = sent.Json();
            Assert.Null(json["scheduleId"]);
            Assert.Equal("Rebar", json.Value<string>("scheduleName"));
        }

        [Fact]
        public async Task Get_schedulable_fields_sends_kind_filter()
        {
            var sent = await Capture.Send(() => ScheduleTools.GetSchedulableFields(9, "", new[] { "Instance" }));

            Assert.Equal("get_schedulable_fields", sent.Command);
            var json = sent.Json();
            Assert.Equal(9, json.Value<long>("scheduleId"));
            Assert.Single(json["kindFilter"]);
        }

        [Fact]
        public async Task Find_schedule_elements_sends_options()
        {
            var sent = await Capture.Send(() => ScheduleTools.FindScheduleElements(9, "", false, true, 33));

            Assert.Equal("find_schedule_elements", sent.Command);
            var json = sent.Json();
            Assert.Equal(9, json.Value<long>("scheduleId"));
            Assert.False(json.Value<bool>("groupByCategory"));
            Assert.True(json.Value<bool>("includeParameters"));
            Assert.Equal(33, json.Value<int>("limit"));
        }

        [Fact]
        public async Task Create_schedule_parses_json_strings_into_arrays()
        {
            var sent = await Capture.Send(() => ScheduleTools.CreateSchedule(
                "Walls", "S1", "[{\"kind\":\"parameter\",\"parameterName\":\"Mark\"}]",
                "[{\"field\":\"Family\",\"op\":\"contains\",\"value\":\"X\"}]", "[]", false));

            Assert.Equal("create_schedule", sent.Command);
            var json = sent.Json();
            Assert.Equal("Walls", json.Value<string>("category"));
            Assert.Equal("S1", json.Value<string>("name"));
            Assert.Equal("parameter", json["fields"][0].Value<string>("kind"));
            Assert.Equal("Family", json["filters"][0].Value<string>("field"));
            Assert.False(json.Value<bool>("isItemized"));
        }

        [Fact]
        public async Task Add_schedule_field_parses_field_object()
        {
            var sent = await Capture.Send(() => ScheduleTools.AddScheduleField(
                "{\"kind\":\"formula\",\"name\":\"F\",\"formula\":\"Volume*2\"}", 5, "", 2, "Head", true, 12.5));

            Assert.Equal("add_schedule_field", sent.Command);
            var json = sent.Json();
            Assert.Equal(5, json.Value<long>("scheduleId"));
            Assert.Equal("formula", json["field"].Value<string>("kind"));
            Assert.Equal(2, json.Value<int>("insertIndex"));
            Assert.Equal("Head", json.Value<string>("columnHeading"));
            Assert.True(json.Value<bool>("hidden"));
            Assert.Equal(12.5, json.Value<double>("columnWidth"));
        }

        [Fact]
        public async Task Update_schedule_field_parses_ref_and_changes()
        {
            var sent = await Capture.Send(() => ScheduleTools.UpdateScheduleField(
                "{\"index\":0}", "{\"hidden\":true}", 5, ""));

            Assert.Equal("update_schedule_field", sent.Command);
            var json = sent.Json();
            Assert.Equal(0, json["fieldRef"].Value<int>("index"));
            Assert.True(json["changes"].Value<bool>("hidden"));
            Assert.Equal(5, json.Value<long>("scheduleId"));
        }

        [Fact]
        public async Task Apply_schedule_filter_sort_omits_unset_sections()
        {
            var sent = await Capture.Send(() => ScheduleTools.ApplyScheduleFilterSort(5, "", null, "[]", null));

            Assert.Equal("apply_schedule_filter_sort", sent.Command);
            var json = sent.Json();
            Assert.Equal(5, json.Value<long>("scheduleId"));
            Assert.Empty(json["sortGroup"]);
            Assert.True(json["filters"] == null || json["filters"].Type == Newtonsoft.Json.Linq.JTokenType.Null);
            Assert.True(json["settings"] == null || json["settings"].Type == Newtonsoft.Json.Linq.JTokenType.Null);
        }

        [Fact]
        public async Task Set_schedule_appearance_parses_column_widths_and_sends_sizes()
        {
            var sent = await Capture.Send(() => ScheduleTools.SetScheduleAppearance(
                42, "", 5.5, 2.5, 3, 4.5, "{\"Mark\":74,\"Volume\":40}"));

            Assert.Equal("set_schedule_appearance", sent.Command);
            var json = sent.Json();
            Assert.Equal(42, json.Value<long>("scheduleId"));
            Assert.Equal(5.5, json.Value<double>("rowHeightMm"));
            Assert.Equal(2.5, json.Value<double>("bodyTextSizeMm"));
            Assert.Equal(3.0, json.Value<double>("headerTextSizeMm"));
            Assert.Equal(4.5, json.Value<double>("titleTextSizeMm"));
            Assert.Equal(74.0, (double)json["columnWidths"]!["Mark"]!);
            Assert.Equal(40.0, (double)json["columnWidths"]!["Volume"]!);
        }

        [Fact]
        public async Task Set_schedule_appearance_omits_column_widths_when_not_passed()
        {
            var sent = await Capture.Send(() => ScheduleTools.SetScheduleAppearance(null, "S", null, 2.5, null, null, null));

            Assert.Equal("set_schedule_appearance", sent.Command);
            var json = sent.Json();
            Assert.Equal("S", json.Value<string>("scheduleName"));
            Assert.True(json["columnWidths"] == null || json["columnWidths"].Type == Newtonsoft.Json.Linq.JTokenType.Null);
            Assert.True(json["rowHeightMm"] == null || json["rowHeightMm"].Type == Newtonsoft.Json.Linq.JTokenType.Null);
        }

        [Fact]
        public async Task Set_schedule_appearance_accepts_column_widths_as_a_json_object()
        {
            var widths = Newtonsoft.Json.Linq.JObject.Parse("{\"标记\":30,\"体积\":40}");
            var sent = await Capture.Send(() => ScheduleTools.SetScheduleAppearance(1, "", null, null, null, null, widths));

            var json = sent.Json();
            Assert.Equal(30.0, (double)json["columnWidths"]!["标记"]!);
            Assert.Equal(40.0, (double)json["columnWidths"]!["体积"]!);
        }

        [Fact]
        public async Task Set_schedule_appearance_accepts_column_widths_as_a_json_string()
        {
            var sent = await Capture.Send(() => ScheduleTools.SetScheduleAppearance(1, "", null, null, null, null, "{\"标记\":30}"));

            Assert.Equal(30.0, (double)sent.Json()["columnWidths"]!["标记"]!);
        }

        [Fact]
        public async Task Set_schedule_appearance_reports_bad_json_as_a_failure_envelope()
        {
            // Parsing happens before the wire call, so no SendOverride is needed.
            var result = await ScheduleTools.SetScheduleAppearance(1, "", null, null, null, null, "not json");

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("columnWidths", failure.Value<string>("error"));
        }

        [Theory]
        [InlineData(true)]
        [InlineData("6")]
        [InlineData(new object[] { new object[] { 6 } })]
        public async Task Set_schedule_appearance_rejects_a_non_numeric_row_height(object rowHeightMm)
        {
            var result = await ScheduleTools.SetScheduleAppearance(1, "", rowHeightMm);

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("rowHeightMm", failure.Value<string>("error"));
            Assert.Contains("must be a number", failure.Value<string>("error"));
        }

        [Fact]
        public async Task Set_schedule_appearance_accepts_an_integer_row_height()
        {
            var sent = await Capture.Send(() => ScheduleTools.SetScheduleAppearance(1, "", 6));

            Assert.Equal(6.0, sent.Json().Value<double>("rowHeightMm"));
        }

        [Fact]
        public async Task Apply_schedule_filter_sort_accepts_objects_and_arrays()
        {
            var filters = Newtonsoft.Json.Linq.JArray.Parse("[{\"fieldName\":\"Level\",\"operator\":\"equals\",\"value\":\"L1\"}]");
            var sortGroup = Newtonsoft.Json.Linq.JArray.Parse("[{\"fieldName\":\"Number\",\"ascending\":false}]");
            var settings = Newtonsoft.Json.Linq.JObject.Parse("{\"showTitle\":true}");

            var sent = await Capture.Send(() => ScheduleTools.ApplyScheduleFilterSort(5, "", filters, sortGroup, settings));

            var json = sent.Json();
            Assert.Equal("Level", json["filters"]![0]!.Value<string>("fieldName"));
            Assert.False(json["sortGroup"]![0]!.Value<bool>("ascending"));
            Assert.True(json["settings"]!.Value<bool>("showTitle"));
        }

        [Fact]
        public async Task Apply_schedule_filter_sort_reports_bad_filter_shape_as_a_failure_envelope()
        {
            var result = await ScheduleTools.ApplyScheduleFilterSort(5, "", 5);

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("filters", failure.Value<string>("error"));
        }

        [Fact]
        public async Task Apply_schedule_filter_sort_reports_bad_settings_json_as_a_failure_envelope()
        {
            var result = await ScheduleTools.ApplyScheduleFilterSort(5, "", null, null, "not json");

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("settings", failure.Value<string>("error"));
        }

        [Fact]
        public async Task Split_schedule_sends_row_counts()
        {
            var sent = await Capture.Send(() => ScheduleTools.SplitSchedule(9, "", new[] { 12, 12, 8 }));

            Assert.Equal("split_schedule", sent.Command);
            var json = sent.Json();
            Assert.Equal(9, json.Value<long>("scheduleId"));
            Assert.Equal(3, json["rowCounts"]!.Count());
            Assert.Equal(12, (int)json["rowCounts"]![0]!);
            Assert.False(json.Value<bool>("merge"));
        }

        [Fact]
        public async Task Split_schedule_sends_rows_per_segment_and_merge()
        {
            var sent = await Capture.Send(() => ScheduleTools.SplitSchedule(null, "S", null, 10, 3, true));

            Assert.Equal("split_schedule", sent.Command);
            var json = sent.Json();
            Assert.Equal("S", json.Value<string>("scheduleName"));
            Assert.Equal(10, json.Value<int>("rowsPerSegment"));
            Assert.Equal(3, json.Value<int>("segmentCount"));
            Assert.True(json.Value<bool>("merge"));
        }

        [Fact]
        public async Task Split_schedule_accepts_a_json_array_of_row_counts()
        {
            var rowCounts = Newtonsoft.Json.Linq.JArray.Parse("[101,101]");
            var sent = await Capture.Send(() => ScheduleTools.SplitSchedule(9, "", rowCounts));

            var json = sent.Json();
            Assert.Equal(2, json["rowCounts"]!.Count());
            Assert.Equal(101, (int)json["rowCounts"]![0]!);
        }

        [Fact]
        public async Task Split_schedule_rejects_row_counts_as_a_json_string()
        {
            var result = await ScheduleTools.SplitSchedule(9, "", "[101,101]");

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("rowCounts", failure.Value<string>("error"));
            Assert.Contains("must be a JSON array", failure.Value<string>("error"));
        }

        [Theory]
        [InlineData(5)]
        [InlineData(true)]
        public async Task Split_schedule_rejects_row_counts_that_are_not_an_array(object rowCounts)
        {
            var result = await ScheduleTools.SplitSchedule(9, "", rowCounts);

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("rowCounts", failure.Value<string>("error"));
        }

        [Theory]
        [InlineData(1.7)]
        [InlineData(true)]
        [InlineData("5")]
        public async Task Split_schedule_rejects_a_non_integer_rows_per_segment(object rowsPerSegment)
        {
            var result = await ScheduleTools.SplitSchedule(9, "", null, rowsPerSegment, 3);

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("rowsPerSegment", failure.Value<string>("error"));
        }

        [Theory]
        [InlineData(1.7)]
        [InlineData(true)]
        [InlineData("3")]
        public async Task Split_schedule_rejects_a_non_integer_segment_count(object segmentCount)
        {
            var result = await ScheduleTools.SplitSchedule(9, "", null, 10, segmentCount);

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("segmentCount", failure.Value<string>("error"));
        }

        [Theory]
        [InlineData("true")]
        [InlineData(1)]
        public async Task Split_schedule_rejects_a_non_boolean_merge(object merge)
        {
            var result = await ScheduleTools.SplitSchedule(9, "", null, null, null, merge);

            var failure = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains("merge", failure.Value<string>("error"));
        }
    }
}
