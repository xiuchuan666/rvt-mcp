using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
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
    /// A Windows path must arrive at the plug-in exactly as the caller wrote it. The Revit 2027.4 field
    /// check reported paths that reached the handler with their backslashes eaten
    /// (<c>C:\Users</c> became <c>CUsers</c>), which pointed at the MCP-to-plug-in transport. This drives
    /// the real MCP client and the real wire serializer, then rebuilds the request line the way the
    /// plug-in transport does, so a loss at any hop fails here.
    /// </summary>
    [Collection("ServerStateConfig")]
    public sealed class CapturePathWireTests
    {
        private static async Task<string> WirePathFor(object argumentValue)
        {
            var root = Path.Combine(Path.GetTempPath(), "rvt-capture-wire-" + System.Guid.NewGuid().ToString("N"));
            var originalConfig = ServerState.Config;
            var originalSend = ToolGateway.SendOverride;
            using var deadline = new CancellationTokenSource(System.TimeSpan.FromSeconds(20));
            var pipeName = "rvt-capture-wire-" + System.Guid.NewGuid().ToString("N");
            using var input = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            using var output = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(input.WaitForConnectionAsync(deadline.Token), output.ConnectAsync(deadline.Token));
            try
            {
                var config = new RvtMcpConfig { Toolsets = new List<string> { "view" } };
                ServerState.Config = config;
                object captured = null;
                ToolGateway.SendOverride = (command, args, timeout) =>
                {
                    captured = args;
                    return Task.FromResult(ToolGateway.InterpretResponse(
                        new JObject { ["success"] = true, ["data"] = new JObject { ["probe"] = command } }));
                };

                var builder = Host.CreateApplicationBuilder();
                builder.Logging.ClearProviders();
                var mcp = builder.Services.AddMcpServer().WithStreamServerTransport(input, input);
                mcp = RuntimeToolFilter.Register(mcp, config, new SessionContext(false, root));
                Program.RegisterToolsets(mcp, ToolsetFilter.Resolve(config), config);
                using var host = builder.Build();
                await host.StartAsync(deadline.Token);
                await using var client = await McpClient.CreateAsync(new StreamClientTransport(output, output), cancellationToken: deadline.Token);

                await client.CallToolAsync("revit_capture_view_image",
                    new Dictionary<string, object> { ["output_path"] = argumentValue }, cancellationToken: deadline.Token);

                // Rebuild the wire request the way ToolGatewayConnection does, then read it back the
                // way the plug-in transport does (request["params"].ToString()).
                var settings = (Newtonsoft.Json.JsonSerializerSettings)typeof(ToolGateway)
                    .GetField("RequestJsonSettings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .GetValue(null)!;
                var line = JObject.FromObject(new { @params = captured },
                    Newtonsoft.Json.JsonSerializer.Create(settings)).ToString(Newtonsoft.Json.Formatting.None);
                var request = JObject.Parse(line);
                var paramsJson = request["params"]?.ToString() ?? "{}";
                return JObject.Parse(paramsJson).Value<string>("output_path");
            }
            finally
            {
                ServerState.Config = originalConfig;
                ToolGateway.SendOverride = originalSend;
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Fact]
        public async Task A_backslash_path_reaches_the_handler_unchanged()
        {
            const string path = @"C:\Users\Administrator\AppData\Local\Temp\acc-test.png";
            Assert.Equal(path, await WirePathFor(path));
        }

        [Fact]
        public async Task A_forward_slash_path_reaches_the_handler_unchanged()
        {
            const string path = "C:/Users/Administrator/AppData/Local/Temp/acc-test.png";
            Assert.Equal(path, await WirePathFor(path));
        }

        [Fact]
        public async Task A_unc_path_reaches_the_handler_unchanged()
        {
            // Refused later by the allowlist, but the transport must not corrupt it first.
            const string path = @"\\server\share\capture.png";
            Assert.Equal(path, await WirePathFor(path));
        }

        [Fact]
        public void The_plugin_request_line_round_trips_a_path_without_consuming_its_backslashes()
        {
            // The same guarantee without the client: serialize with the gateway settings, read back with
            // the plug-in's request["params"].ToString(). A single hop that unescaped twice would fail.
            var path = @"C:\Users\Administrator\AppData\Local\Bimwright\rvt-mcp\captures\acc02.png";
            var settings = new Newtonsoft.Json.JsonSerializerSettings
            {
                NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore,
                Converters = { new McpJsonInput.JsonElementConverter() }
            };
            var line = JObject.FromObject(new { @params = new { output_path = path } },
                Newtonsoft.Json.JsonSerializer.Create(settings)).ToString(Newtonsoft.Json.Formatting.None);

            // The line is valid JSON: every backslash is doubled, as the JSON grammar requires.
            Assert.Contains(@"C:\\Users\\Administrator", line);
            var pluginView = JObject.Parse(JObject.Parse(line)["params"]!.ToString()).Value<string>("output_path");
            Assert.Equal(path, pluginView);
        }
    }
}
