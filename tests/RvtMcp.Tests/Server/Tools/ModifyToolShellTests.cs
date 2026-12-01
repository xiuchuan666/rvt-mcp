using System.Linq;
using System.Threading.Tasks;
using RvtMcp.Server;
using RvtMcp.Tests.Helpers;
using Xunit;

namespace RvtMcp.Tests
{
    public class ModifyToolShellTests
    {
        [Fact]
        public async Task Set_wall_top_sends_ids_level_and_offset()
        {
            var sent = await Capture.Send(() => ModifyTools.SetWallTop(new long[] { 11, 12 }, "Roof", 150));

            Assert.Equal("set_wall_top", sent.Command);
            var json = sent.Json();
            Assert.Equal(12, json["wall_ids"].Value<long>(1));
            Assert.Equal("Roof", json.Value<string>("top_level"));
            Assert.Equal(150, json.Value<double>("top_offset"));
        }

        [Fact]
        public async Task Operate_element_sends_the_target_view()
        {
            var sent = await Capture.Send(() => ModifyTools.OperateElement("hide", "[11, 12]", 255, 0, 0, 342880));

            Assert.Equal("operate_element", sent.Command);
            var json = sent.Json();
            Assert.Equal("hide", json.Value<string>("operation"));
            Assert.Equal(2, json["elementIds"]!.Count());
            Assert.Equal(342880, json.Value<long>("viewId"));
        }
    }
}
