using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Server;
using RvtMcp.Server.Memory;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>
    /// Drives the schedule and sheet tools through a real MCP client, so the SDK binds the arguments
    /// exactly as a client would. The seam tests call the handlers directly and never exercise that
    /// binding, which is why a wrong JSON kind used to reach the client as the SDK's bare
    /// "An error occurred invoking ..." instead of an answer from the tool. No Revit endpoint is
    /// opened: the transport is a test-only pipe pair and the gateway send is overridden.
    /// </summary>
    [Collection("ServerStateConfig")]
    public sealed class ScheduleArgumentBindingTests
    {
        private static async Task WithClient(Func<McpClient, Task> body)
        {
            var root = Path.Combine(Path.GetTempPath(), "rvt-schedule-bind-" + Guid.NewGuid().ToString("N"));
            var originalConfig = ServerState.Config;
            var originalSend = ToolGateway.SendOverride;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var pipeName = "rvt-schedule-bind-" + Guid.NewGuid().ToString("N");
            using var input = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var output = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(input.WaitForConnectionAsync(deadline.Token), output.ConnectAsync(deadline.Token));
            try
            {
                var config = new RvtMcpConfig { Toolsets = new List<string> { "schedule", "sheets" } };
                ServerState.Config = config;
                ToolGateway.SendOverride = (command, args, timeout) =>
                    Task.FromResult(ToolGateway.InterpretResponse(
                        new JObject { ["success"] = true, ["data"] = new JObject { ["probe"] = command } }));

                var builder = Host.CreateApplicationBuilder();
                builder.Logging.ClearProviders();
                var mcp = builder.Services.AddMcpServer().WithStreamServerTransport(input, input);
                mcp = RuntimeToolFilter.Register(mcp, config, new SessionContext(false, root));
                Program.RegisterToolsets(mcp, ToolsetFilter.Resolve(config), config);
                using var host = builder.Build();
                await host.StartAsync(deadline.Token);
                await using var client = await McpClient.CreateAsync(new StreamClientTransport(output, output),
                    cancellationToken: deadline.Token);
                await body(client);
                await client.DisposeAsync();
                await host.StopAsync(deadline.Token);
            }
            finally
            {
                ServerState.Config = originalConfig;
                ToolGateway.SendOverride = originalSend;
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static async Task<CallToolResult> Call(McpClient client, string tool, Dictionary<string, object> args)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            return await client.CallToolAsync(tool, args, cancellationToken: deadline.Token);
        }

        private static string Text(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

        private static void AssertFailureEnvelope(CallToolResult result, string parameter)
        {
            Assert.True(result.IsError);
            var text = Text(result);
            // The SDK's own binding failure carries no envelope and names the tool, not the argument.
            Assert.DoesNotContain("An error occurred invoking", text);
            var failure = JObject.Parse(text);
            Assert.False(failure.Value<bool>("success"));
            Assert.Contains(parameter, failure.Value<string>("error"));
        }

        [Fact]
        public async Task Column_widths_as_a_json_object_succeeds()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_set_schedule_appearance", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["columnWidths"] = new Dictionary<string, object> { ["标记"] = 30, ["体积"] = 40 }
                });

                Assert.NotEqual(true, result.IsError);
                Assert.Contains("set_schedule_appearance", Text(result));
            });
        }

        [Fact]
        public async Task Column_widths_as_json_text_succeeds()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_set_schedule_appearance", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["columnWidths"] = "{\"标记\":30}"
                });

                Assert.NotEqual(true, result.IsError);
                Assert.Contains("set_schedule_appearance", Text(result));
            });
        }

        [Fact]
        public async Task Column_widths_that_is_not_json_returns_a_readable_envelope()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_set_schedule_appearance", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["columnWidths"] = "not json"
                });

                AssertFailureEnvelope(result, "columnWidths");
            });
        }

        [Fact]
        public async Task Filters_as_a_json_object_returns_a_readable_envelope()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_apply_schedule_filter_sort", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["filters"] = new Dictionary<string, object> { ["fieldName"] = "Level" }
                });

                AssertFailureEnvelope(result, "filters");
            });
        }

        [Theory]
        [InlineData(1.7)]
        [InlineData(true)]
        [InlineData("1")]
        public async Task A_non_integer_segment_index_returns_a_readable_envelope(object segmentIndex)
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_place_schedule_on_sheet", new Dictionary<string, object>
                {
                    ["xMm"] = 100,
                    ["yMm"] = 50,
                    ["sheetId"] = 8736626,
                    ["scheduleId"] = 10310280,
                    ["segmentIndex"] = segmentIndex
                });

                AssertFailureEnvelope(result, "segmentIndex");
            });
        }

        [Fact]
        public async Task Row_counts_as_json_text_returns_a_readable_envelope()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_split_schedule", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["rowCounts"] = "[101,101]"
                });

                AssertFailureEnvelope(result, "rowCounts");
            });
        }

        [Fact]
        public async Task Row_counts_as_a_number_returns_a_readable_envelope()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_split_schedule", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["rowCounts"] = 5
                });

                AssertFailureEnvelope(result, "rowCounts");
            });
        }

        [Fact]
        public async Task A_non_boolean_merge_returns_a_readable_envelope()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_split_schedule", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["merge"] = "true"
                });

                AssertFailureEnvelope(result, "merge");
            });
        }

        [Fact]
        public async Task A_non_numeric_row_height_returns_a_readable_envelope()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_set_schedule_appearance", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["rowHeightMm"] = "6"
                });

                AssertFailureEnvelope(result, "rowHeightMm");
            });
        }

        [Fact]
        public async Task An_empty_row_counts_array_is_a_valid_shape_and_reaches_the_tool()
        {
            await WithClient(async client =>
            {
                // An empty array is the right shape, so the MCP layer forwards it; refusing it is the
                // plugin's job (SplitScheduleHandler -> ValidateRowCounts), covered by the seam tests.
                var result = await Call(client, "revit_split_schedule", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["rowCounts"] = Array.Empty<int>()
                });

                Assert.DoesNotContain("An error occurred invoking", Text(result));
                Assert.Contains("split_schedule", Text(result));
            });
        }

        [Fact]
        public async Task A_non_numeric_column_width_value_reaches_the_tool_as_a_valid_shape()
        {
            await WithClient(async client =>
            {
                var result = await Call(client, "revit_set_schedule_appearance", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["columnWidths"] = new Dictionary<string, object> { ["标记"] = "wide" }
                });

                // The object shape is right, so the MCP layer forwards it and the plugin refuses the
                // non-numeric width (covered by the seam test). What must never happen is the SDK
                // failing to bind the call.
                Assert.DoesNotContain("An error occurred invoking", Text(result));
                Assert.Contains("set_schedule_appearance", Text(result));
            });
        }

        [Fact]
        public async Task A_numeric_row_height_and_row_counts_succeed()
        {
            await WithClient(async client =>
            {
                var appearance = await Call(client, "revit_set_schedule_appearance", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["rowHeightMm"] = 6
                });
                Assert.NotEqual(true, appearance.IsError);
                Assert.Contains("set_schedule_appearance", Text(appearance));

                var split = await Call(client, "revit_split_schedule", new Dictionary<string, object>
                {
                    ["scheduleId"] = 42,
                    ["rowCounts"] = new[] { 101, 101 }
                });
                Assert.NotEqual(true, split.IsError);
                Assert.Contains("split_schedule", Text(split));
            });
        }
    }
}
