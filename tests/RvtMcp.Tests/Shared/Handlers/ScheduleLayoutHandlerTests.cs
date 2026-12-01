using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests;

/// <summary>
/// Drives the three schedule layout handlers against the shared seam: the normal path, the
/// refusals that must happen before a transaction, and the rule that an uncommitted transaction
/// never reports success.
/// </summary>
public class ScheduleLayoutHandlerTests
{
    private static readonly Lazy<Func<string, JObject>> Probe =
        new(() => HandlerProbe.Compile(ScheduleLayoutSeam.Seam, ScheduleLayoutSeam.Sources));

    /// <summary>Same seam compiled as Revit 2024+, where ViewSchedule exposes the row-height override.</summary>
    private static readonly Lazy<Func<string, JObject>> Probe2024 =
        new(() => HandlerProbe.Compile(ScheduleLayoutSeam.Seam, ScheduleLayoutSeam.Sources,
            new[] { "REVIT2024_OR_GREATER", "REVIT2024" }));

    [Fact]
    public void Appearance_applies_text_size_and_column_width_and_reads_both_back()
    {
        var result = Probe.Value("appearance_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(2.5, data["bodyText"]!.Value<double>("sizeMm"), 2);
        Assert.Equal(74.0, data["columns"]![0].Value<double>("widthMm"), 1);
        Assert.Equal("Mark", data["columns"]![0].Value<string>("field"));
        Assert.Equal(1, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_creates_a_text_type_when_no_type_has_the_requested_size()
    {
        var result = Probe.Value("appearance_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(2, result.Value<int>("textTypes"));
        Assert.Empty(result["data"]!["warnings"]!);
    }

    [Fact]
    public void Appearance_fails_on_an_unknown_field_and_lists_the_available_ones()
    {
        var result = Probe.Value("appearance_unknown_field");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("Unknown schedule field: Nope", error);
        Assert.Contains("Mark, Volume", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_refuses_a_call_with_nothing_to_change()
    {
        var result = Probe.Value("appearance_no_change");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Nothing to change", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_requires_a_schedule_selector()
    {
        var result = Probe.Value("appearance_missing_schedule");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("scheduleId or scheduleName", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_reports_an_uncommitted_transaction_as_a_failure()
    {
        var result = Probe.Value("appearance_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
    }

    [Fact]
    public void Appearance_sets_the_row_height_when_the_version_exposes_it()
    {
        // The seam compiles without REVIT2024_OR_GREATER, so this proves the 2022/2023 refusal.
        var result = Probe.Value("appearance_row_height");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("added in Revit 2024", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_reports_the_rendered_row_height_when_revit_enlarges_the_request()
    {
        // Revit 2024+: RowHeight reads back the 1 mm request, but the rendered body rows are 5 mm.
        // The response must carry the measured height and say why it is larger.
        var result = Probe2024.Value("appearance_row_height_enlarged");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.True(data.Value<bool>("rowHeightApplied"));
        Assert.True(data.Value<bool>("rowHeightMeasured"));
        Assert.Equal(5.0, data.Value<double>("rowHeightMm"), 2);
        Assert.Equal(1.0, data.Value<double>("rowHeightRequestedMm"), 2);
        var warnings = data["warnings"]!.Select(warning => warning.Value<string>()).ToArray();
        Assert.Contains(warnings, warning => warning.Contains("实际渲染行高") && warning.Contains("放大"));
    }

    [Fact]
    public void Appearance_does_not_warn_when_revit_renders_the_requested_row_height()
    {
        var result = Probe2024.Value("appearance_row_height");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(5.0, data.Value<double>("rowHeightMm"), 2);
        Assert.Empty(data["warnings"]!);
    }

    [Theory]
    [InlineData("appearance_zero_row_height")]
    [InlineData("appearance_negative_row_height")]
    public void Appearance_refuses_a_row_height_that_cannot_render(string scenario)
    {
        // The MCP layer accepts any JSON number; a zero or negative height has to be refused with a
        // reason instead of reaching Revit.
        var result = Probe2024.Value(scenario);

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("rowHeightMm", result.Value<string>("error"));
        Assert.Contains("greater than zero", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Appearance_refuses_a_column_width_that_is_not_a_number()
    {
        var result = Probe.Value("appearance_non_numeric_width");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("columnWidths['Mark']", result.Value<string>("error"));
        Assert.Contains("must be a number", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_creates_the_requested_segments_and_reports_heights()
    {
        var result = Probe.Value("split_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(3, data.Value<int>("segmentCount"));
        Assert.Equal(32, data.Value<int>("totalRows"));
        Assert.Equal(3, result["data"]!["segments"]!.Count());
        Assert.Equal(12, data["segments"]![0].Value<int>("rows"));
        Assert.Equal(12, data["segments"]![1].Value<int>("rows"));
        Assert.Equal(8, data["segments"]![2].Value<int>("rows"));
        Assert.Equal(1, result.Value<int>("transactions"));
        Assert.Equal(3, result.Value<int>("segments"));
    }

    [Fact]
    public void Split_reports_each_segment_height_from_title_header_and_rows()
    {
        var result = Probe.Value("split_normal");

        // 10 + 6 + 12 × 5 = 76 mm for a full segment.
        Assert.Equal(76.0, result["data"]!["segments"]![0].Value<double>("heightMm"), 1);
        Assert.Equal(56.0, result["data"]!["segments"]![2].Value<double>("heightMm"), 1);
    }

    [Fact]
    public void Split_computes_segment_heights_from_the_rendered_row_height()
    {
        // The override says 1 mm, but Revit renders 5 mm rows. Heights must use 5 mm, and the
        // warning must say the split plans against the rendered height.
        var result = Probe2024.Value("split_enlarged_row_height");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(5.0, data.Value<double>("rowHeightMm"), 1);
        // 10 + 6 + 12 × 5 = 76 mm, not 10 + 6 + 12 × 1 = 28 mm.
        Assert.Equal(76.0, data["segments"]![0].Value<double>("heightMm"), 1);
        var warnings = data["warnings"]!.Select(warning => warning.Value<string>()).ToArray();
        Assert.Contains(warnings, warning => warning.Contains("实际渲染行高") && warning.Contains("放大"));
    }

    [Fact]
    public void Split_counts_the_rows_revit_renders_not_the_table_body_rows()
    {
        // Revit's table body also holds the column-header row and a blank row that never print.
        // Row counts must follow the sheet, or every split overruns by two rows.
        var result = Probe.Value("split_table_rows_exceed_rendered");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(32, result["data"]!.Value<int>("totalRows"));
        Assert.Equal(12, result["data"]!["segments"]![0].Value<int>("rows"));
    }

    [Fact]
    public void Split_plans_each_segment_from_the_actual_height_of_its_rows()
    {
        // Row 4 renders 16 mm because its text wraps; an average row height would plan 52 mm as
        // 42.7 mm and push a row into the next segment.
        var result = Probe.Value("split_nonuniform_rendered_rows");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var data = result["data"];
        Assert.Equal(5, data["segments"]![0].Value<int>("rows"));
        // 10 + 6 + 5 + 5 + 5 + 5 + 16 = 52 mm.
        Assert.Equal(52.0, data["segments"]![0].Value<double>("heightMm"), 2);
        // The cap Revit receives is a hair shorter so the next segment's first row stays out.
        Assert.Equal(52.0 - 0.003048, result["splitHeightsMm"]![0].Value<double>(), 6);
    }

    [Fact]
    public void Split_refuses_when_neither_rendered_rows_nor_a_row_height_are_available()
    {
        // Without rendered rows there is no way to place the boundary exactly; guessing would
        // misallocate rows, so the call fails and names what is missing.
        var result = Probe.Value("split_no_rendered_rows");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("could not be measured", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_points_a_whole_schedule_placement_at_segment_zero()
    {
        // A schedule placed before the split would otherwise keep drawing every row beside the
        // new segments, as Revit does for an unsplit instance (SegmentIndex -1).
        var result = Probe.Value("split_remaps_placed_instance");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.Equal(1, result["data"]!.Value<int>("remapped_instances"));
        Assert.Equal(1, result.Value<int>("instances"));
        Assert.Equal(0, result["instanceSegments"]![0].Value<int>());
    }

    [Fact]
    public void Split_refuses_row_counts_that_do_not_add_up()    {
        var result = Probe.Value("split_mismatch");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("33 rows", result.Value<string>("error"));
        Assert.Contains("renders 32 rows", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_expands_rows_per_segment_and_gives_the_remainder_to_the_last()
    {
        var result = Probe.Value("split_rows_per_segment");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        var segments = result["data"]!["segments"]!;
        Assert.Equal(10, segments[0].Value<int>("rows"));
        Assert.Equal(10, segments[1].Value<int>("rows"));
        Assert.Equal(12, segments[2].Value<int>("rows"));
    }

    [Fact]
    public void Split_merge_returns_a_single_segment_and_keeps_no_heights()
    {
        var result = Probe.Value("split_merge");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("merged"));
        Assert.Equal(1, result["data"]!.Value<int>("segmentCount"));
        Assert.Equal(1, result.Value<int>("segments"));
        // A merge leaves one segment holding every body row; reporting 0 rows hid that.
        Assert.Equal(32, result["data"]!["segments"]![0].Value<int>("rows"));
        Assert.Equal(32, result["data"]!.Value<int>("totalRows"));
    }

    [Fact]
    public void Split_refuses_a_schedule_filtered_by_sheet()
    {
        var result = Probe.Value("split_sheet_filtered");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("filtered by sheet", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Theory]
    [InlineData("split_zero_row_count", "rowCounts[0]")]
    [InlineData("split_negative_row_count", "rowCounts[0]")]
    [InlineData("split_empty_row_counts", "at least one segment")]
    public void Split_refuses_row_counts_that_cannot_describe_a_segment(string scenario, string expected)
    {
        var result = Probe.Value(scenario);

        Assert.False(result.Value<bool>("success"));
        Assert.Contains(expected, result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }
    [Fact]
    public void Split_refuses_a_call_with_no_rows_or_merge()
    {
        var result = Probe.Value("split_no_input");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("Nothing to do", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Split_reports_an_uncommitted_transaction_as_a_failure()
    {
        var result = Probe.Value("split_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
        // The transaction rolled back, so the schedule is still one segment.
        Assert.Equal(1, result.Value<int>("segments"));
    }

    [Fact]
    public void Place_passes_minus_one_for_an_unsplit_schedule_and_reports_zero()
    {
        // Revit rejects segment 0 in ScheduleSheetInstance.Create while the schedule is unsplit; the
        // whole schedule is stored as segment -1.
        var result = Probe.Value("place_unsplit");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("placed"));
        Assert.Equal(0, result["data"]!.Value<int>("segmentIndex"));
        Assert.Equal(1, result.Value<int>("instances"));
        Assert.Equal(-1, result["instanceSegments"]![0].Value<int>());
    }

    [Fact]
    public void Place_sends_the_requested_segment_index()
    {
        var result = Probe.Value("place_normal");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.True(result["data"]!.Value<bool>("placed"));
        Assert.Equal(1, result["data"]!.Value<int>("segmentIndex"));
        Assert.Equal(2, result["data"]!.Value<int>("segmentCount"));
    }

    [Fact]
    public void Place_refuses_a_segment_index_beyond_the_split()
    {
        var result = Probe.Value("place_out_of_range");

        Assert.False(result.Value<bool>("success"));
        var error = result.Value<string>("error");
        Assert.Contains("out of range", error);
        Assert.Contains("1 segment", error);
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Place_refuses_a_negative_segment_index()
    {
        var result = Probe.Value("place_negative_index");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("out of range", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("transactions"));
    }

    [Fact]
    public void Place_returns_the_existing_instance_instead_of_duplicating()
    {
        var result = Probe.Value("place_duplicate");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("placed"));
        Assert.True(result["data"]!.Value<bool>("already_present"));
        Assert.Equal(70, result["data"]!.Value<long>("schedule_instance_id"));
        Assert.False(result["data"]!.Value<bool>("moved"));
        Assert.Equal("already_placed", result["data"]!.Value<string>("placement"));
        Assert.Equal(1, result.Value<int>("instances"));
    }

    [Fact]
    public void Place_moves_an_existing_instance_to_the_requested_point()
    {
        var result = Probe.Value("place_duplicate_moves");

        Assert.True(result.Value<bool>("success"), result.Value<string>("error"));
        Assert.False(result["data"]!.Value<bool>("placed"));
        Assert.True(result["data"]!.Value<bool>("already_present"));
        Assert.True(result["data"]!.Value<bool>("moved"));
        Assert.Equal("moved", result["data"]!.Value<string>("placement"));
        Assert.Equal(70, result["data"]!.Value<long>("schedule_instance_id"));
        Assert.Equal(100, result["data"]!["point"]!.Value<double>("x_mm"), 1);
        Assert.Equal(50, result["data"]!["point"]!.Value<double>("y_mm"), 1);
        Assert.Equal(100, result["instancePointsMm"]![0]!.Value<double>("x_mm"), 1);
        Assert.Equal(50, result["instancePointsMm"]![0]!.Value<double>("y_mm"), 1);
        Assert.Equal(1, result.Value<int>("instances"));
    }

    [Fact]
    public void Place_does_not_report_success_when_the_transaction_did_not_commit()
    {
        var result = Probe.Value("place_uncommitted");

        Assert.False(result.Value<bool>("success"));
        Assert.Contains("did not commit", result.Value<string>("error"));
        Assert.Equal(0, result.Value<int>("instances"));
    }
}
