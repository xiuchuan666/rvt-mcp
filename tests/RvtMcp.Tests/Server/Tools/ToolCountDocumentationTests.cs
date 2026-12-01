using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToolCountDocumentationTests
    {
        [Fact]
        public void Current_documentation_matches_golden_tool_counts()
        {
            var root = GetRepoRoot();
            var goldenRoot = Path.Combine(root, "tests", "RvtMcp.Tests", "Golden");
            var standard = ReadToolCount(Path.Combine(goldenRoot, "tools-list.json"));
            var adaptive = ReadToolCount(Path.Combine(goldenRoot, "tools-list-adaptive-bake.json"));

            foreach (var readmeName in new[] { "README.md", "README.vi.md", "README.zh-CN.md", "README.ja.md" })
            {
                var readme = File.ReadAllText(Path.Combine(root, readmeName));
                Assert.Contains("MCP-" + standard + "%20tools", readme);
                Assert.Contains("| `--toolsets all` | **" + standard + "**", readme);
                Assert.Contains("| `all` + adaptive bake | **" + adaptive + "**", readme);
            }

            var changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
            Assert.Contains("`--toolsets all` **" + standard + "**, adaptive bake **" + adaptive + "**", changelog);
        }

        [Fact]
        public void Readmes_quote_the_default_golden_for_the_bare_server_count()
        {
            // The bare count used to be hardcoded in four places (READMEs, the setup-package
            // smoke test and a unit assertion) and drifted to 63 while the server shipped 64.
            // tools-list-default.json is now the one source; every quoted bare count must match it.
            var root = GetRepoRoot();
            var expected = ReadToolCount(Path.Combine(root, "tests", "RvtMcp.Tests", "Golden", "tools-list-default.json"));

            foreach (var (readmeName, summaryPattern) in SummaryPatterns)
            {
                var readme = File.ReadAllText(Path.Combine(root, readmeName));

                var row = Regex.Match(readme, @"\|[^|\r\n]*`rvt-mcp\.exe`\s*\|\s*\*\*(\d+)\*\*");
                Assert.True(row.Success, readmeName + " has no bare `rvt-mcp.exe` row.");
                Assert.True(int.Parse(row.Groups[1].Value) == expected,
                    readmeName + " bare row says " + row.Groups[1].Value + ", default golden says " + expected + ".");

                var summary = Regex.Match(readme, summaryPattern);
                Assert.True(summary.Success, readmeName + " has no bare-default summary sentence.");
                Assert.True(int.Parse(summary.Groups[1].Value) == expected,
                    readmeName + " summary says " + summary.Groups[1].Value + ", default golden says " + expected + ".");
            }
        }

        private static readonly (string Readme, string SummaryPattern)[] SummaryPatterns =
        {
            ("README.md", @"(\d+) bare defaults\."),
            ("README.vi.md", @"(\d+) bare defaults\."),
            ("README.zh-CN.md", @"裸服务器默认为 (\d+) 个"),
            ("README.ja.md", @"素の既定が (\d+) 件"),
        };

        private static int ReadToolCount(string path)
        {
            return JObject.Parse(File.ReadAllText(path)).Value<int>("tool_count");
        }

        private static string GetRepoRoot([CallerFilePath] string testFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(testFile)!, "..", "..", "..", ".."));
        }
    }
}
