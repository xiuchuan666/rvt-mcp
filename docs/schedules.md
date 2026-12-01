# Schedule inputs and rendered rows

`revit_create_schedule` accepts `phase` as a phase name or element ID string.
When omitted, a phase-aware schedule uses the active view's phase. If that view
has no valid phase, specify `phase`; creation fails with an explanation instead
of choosing a different project phase.

The `fields`, `filters` and `sortGroup` arguments are JSON array strings:

```json
{
  "category": "Rooms",
  "name": "Rooms by level",
  "phase": "New Construction",
  "fields": "[{\"parameterName\":\"Number\"},{\"parameterName\":\"Name\"},{\"parameterName\":\"Level\"}]",
  "filters": "[{\"fieldName\":\"Level\",\"operator\":\"equals\",\"value\":\"Level 1\"}]",
  "sortGroup": "[{\"fieldName\":\"Number\",\"ascending\":false}]"
}
```

Use names present in the active model. `category`, `parameterName`, `fieldName` and `phase`
are the document's actual Revit display names, which may be localized. For example, a
Chinese wall schedule uses `category="墙"` and `parameterName="族与类型"`; an English one
uses `category="Walls"` and `parameterName="Family and Type"`. Call
`revit_get_schedulable_fields` before adding a parameter field, and `revit_list_phases`
when the phase name is uncertain. A filter or sort field must be included in the schedule. ElementId fields accept a numeric ID or an unambiguous name
within the referenced element category; use an ID when a name is ambiguous.

`revit_update_schedule_field` takes JSON object strings: use
`fieldRef="{\"fieldName\":\"Level\"}"` and `changes="{\"hidden\":true}"`
to hide a filter column. `fieldIndex` is an alternative field reference; a plain
field name or number is not a JSON object.

Both create and apply-filter/sort accept boolean `ascending`, or string
`order` / `sortOrder` with `Ascending` or `Descending`. Conflicting directions
and invalid alias values are rejected.

`columnWidth` on `revit_add_schedule_field` and `revit_update_schedule_field` is
in millimeters and sets both the sheet and grid column widths. Their responses
return the width actually retained by Revit; `revit_get_schedule_definition`
reads the same sheet width in millimeters. `isTotal` maps to the real Revit
`DisplayType=Totals/Standard` property and is read back after writing;
`isPercentage` is read-only and derived from `FieldType`, not a boolean setter.
`displayType` also supports `Min`, `Max` and `MinMax` where Revit permits them.

Calculated (formula) fields cannot be created or edited through the Revit public
API: `AddField(ScheduleFieldType.Formula)` is rejected and `ScheduleField` exposes
no formula-text getter or setter (verified on Revit 2027). `type="formula"` in
`revit_create_schedule`/`revit_add_schedule_field` and the `formula` change key in
`revit_update_schedule_field` are rejected with this explanation; create formula
fields in the Revit UI. `revit_get_schedule_formulas` reports such fields with
`formulaTextAvailable=false` and, for percentage fields, their `percentageOf` and
`percentageBy` operands. Combined-parameter fields are authorable through
`ScheduleDefinition.InsertCombinedParameterField` (available since at least Revit
2022); use `type="combined"` with `segments` referencing schedulable parameter
names or IDs. A combined field needs at least two segments — Revit rejects
single-segment lists (`IsValidCombinedParameters=false`); use a parameter field
for a single parameter. Segments support `prefix`/`separator`/`suffix` only — the
Revit API exposes no truncation members in any version, so `truncated`/
`numberOfCharacters` are rejected on write and not reported on read.

`revit_get_schedule_data` reads rendered text through `ViewSchedule.GetCellText`.
`rows` preserves Revit body-row indices for pagination. The parallel `rowKinds`
array identifies `header`, `blank`, `text` and `data` rows; use this array when
counting data rows. `text` covers other native text-only rows, including group
labels, without claiming that every body row is an element.

## Sheet layout

`revit_set_schedule_appearance` sets how one schedule prints. Every argument is
optional, but at least one is required:

| Argument | Effect |
|---|---|
| `rowHeightMm` | Body row height. Sets `RowHeightOverride = All` then `RowHeight`. **Revit 2024+ only**; older versions reject the call before any edit. |
| `bodyTextSizeMm` | Text size of body rows. |
| `headerTextSizeMm` | Text size of the column header. |
| `titleTextSizeMm` | Text size of the schedule title. |
| `columnWidths` | JSON object of the schedule's own field name to width in mm, e.g. `{"Mark":74}`. Names are matched case-insensitively against `ScheduleField.GetName()`. |

A requested text size reuses any `TextNoteType` whose `TEXT_SIZE` is within
0.01 mm; otherwise the default text type is duplicated, the copy's `TEXT_SIZE` is
set, and the copy is named `Schedule Body {mm}mm` (or the localized form when
that name is taken). Revit can retain a different size than requested, in which
case the response carries a warning. An unknown column name fails the whole call
and lists the available field names, so a typo never leaves a partial edit. The
response returns the width, size and row height Revit actually retained.

### Accepted argument shapes

The MCP SDK binds arguments to the tool's declared CLR types, so a mismatched
JSON kind used to surface as the SDK's bare `An error occurred invoking ...`
before the tool could explain itself. These tools now take permissive parameter
types and validate inside the tool. A wrong shape returns a failure envelope the
agent can read:

```json
{"success":false,"error":"columnWidths 不是合法的 JSON 对象：…（columnWidths must be a JSON object containing valid JSON text.）"}
```

| Tool | Argument | Accepted |
|---|---|---|
| `revit_set_schedule_appearance` | `rowHeightMm`, `bodyTextSizeMm`, `headerTextSizeMm`, `titleTextSizeMm` | JSON number. Numeric text such as `"6"`, booleans and arrays are rejected, not coerced. |
| `revit_set_schedule_appearance` | `columnWidths` | JSON object, or the same object as JSON text (`"{\"Mark\":74}"`). A non-numeric width or invalid JSON is rejected. |
| `revit_apply_schedule_filter_sort` | `filters`, `sortGroup` | JSON array, or the same array as JSON text. |
| `revit_apply_schedule_filter_sort` | `settings` | JSON object, or the same object as JSON text. |
| `revit_split_schedule` | `rowCounts` | JSON array of integers only — JSON text (`"[101,101]"`) is rejected so the counts are never a string by accident. |
| `revit_split_schedule` | `rowsPerSegment`, `segmentCount` | JSON integer. An integer-valued number such as `2.0` is accepted; `1.7`, `true` and `"3"` are rejected. |
| `revit_split_schedule` | `merge` | JSON boolean. The text `"true"` is rejected. |
| `revit_place_schedule_on_sheet` | `segmentIndex` | JSON integer. An integer-valued number such as `1.0` is accepted; `1.7`, `true` and `"1"` are rejected. |

### Row height: requested vs rendered

`RowHeight` readback echoes the requested value even when Revit renders a taller
row because the text needs the room. After the commit the tool measures the
actual per-row height from `GetScheduleHeightsOnSheet().GetBodyRowHeights()`
(sum ÷ usable rows) and compares it with the request within 0.01 mm:

- `rowHeightMm` in the response is the **rendered** height, not the request.
- `rowHeightRequestedMm` echoes the request.
- `rowHeightMeasured` is true when the response value was measured from rendered
  rows; `rowHeightApplied` still reports whether the write itself was accepted.
- On a mismatch the response adds a warning such as
  `Revit 实际渲染行高 4.68 mm，请求 1 mm；Revit 会按文字所需的最小行高放大。`

`revit_split_schedule` splits one schedule across sheets by body rows:

```json
{ "scheduleName": "Door Schedule", "rowCounts": [12, 12, 8] }
{ "scheduleName": "Door Schedule", "rowsPerSegment": 10, "segmentCount": 3 }
{ "scheduleName": "Door Schedule", "merge": true }
```

`rowCounts` must sum to the number of **rendered data rows** the schedule shows,
which the error message reports when it does not. Revit's `TableData` body also
holds the column-header row and a blank row that never print, so a schedule whose
table reports 9 rows may render 7; counting rendered rows is what keeps the split
on the rows a reader sees. With `rowsPerSegment` + `segmentCount` the last segment
takes the remainder. `merge=true` merges every segment back into one, and the
single reported segment carries `rows` = the schedule's whole rendered row count
(it used to report 0).

Segment heights come from `GetScheduleHeightsOnSheet()`: title + column header +
the rendered height of exactly the rows that segment shows, returned per segment
in mm. `ViewSchedule.Split` takes one height per segment except the last, each the
segment's own height, so the last segment is sized by the rest. Using each row's
actual rendered height matters because a wrapped row renders taller than its
neighbours; planning with an average height silently moves rows across the
boundary (a [4, 5] plan on a seven-row schedule rendered 4 then 3). Each cap
is a hair shorter than that sum (`SplitClearanceFeet`, 1e-5 ft) because Revit
keeps a row while the row's top edge lies below the segment height, so the next
segment's first row is never pulled in.

The row height reported is the one Revit actually renders, so a split after
`rowHeightMm=1` on 4.68 mm rows plans against 4.68 mm and warns that Revit
enlarged the rows; planning against the request would under-size every segment.
When Revit reports no rendered rows and no row height is available, the call
fails instead of guessing; when a row height but no rendered rows is available,
the title + header + rows × row height estimate is used and the response warns.
A schedule filtered by sheet cannot be split. A schedule already placed on a
sheet is remapped: an instance that showed the whole schedule (`SegmentIndex`
-1) now shows segment 0, the way Revit's UI splits a placed schedule, and the
response reports how many instances changed in `remapped_instances`. The whole
layout change runs in one transaction, so a failure never leaves a half-split
schedule.

`revit_place_schedule_on_sheet` takes an optional `segmentIndex` (default 0) for
a split schedule and returns `segmentIndex` and `segmentCount`. An unsplit
schedule is placed whole: Revit stores it as segment -1 and rejects segment 0 in
`ScheduleSheetInstance.Create`, so the handler passes -1 and still reports
`segmentIndex` 0. An index beyond the split fails and names how many segments
exist. The same schedule segment on the same sheet is never duplicated: if it
already sits at the requested point the response returns the existing
`schedule_instance_id` with `placement="already_placed"` and `moved=false`;
otherwise the instance is moved to that point (`placement="moved"`,
`moved=true`, with `before_point_mm`, `point` and `position_error_mm`). The
committed point is read back and a move Revit did not keep is reported as a
failure, as `revit_place_view_on_sheet` does for a viewport.

Real-machine acceptance for all three tools is the project owner's. These five
defects — argument shapes failing inside the SDK, a row-height readback that
reported the request instead of what Revit renders, `merge=true` reporting 0 rows,
parameter type mismatches surfacing as bare SDK exceptions, and a split that
counted Revit's non-printing table rows and planned with an average row height —
were found on Revit 2027.4. The seam tests had missed them because they call the
handlers directly, share one row count for the table and the sheet, and bypass the
SDK's argument binding, so the coverage now includes tool-shell tests, contract
tests, `ScheduleArgumentBindingTests`, which drives the tools through a real
`McpClient` and asserts a readable envelope for every wrong shape, and seam
scenarios where the rendered rows differ from the table's row count.

