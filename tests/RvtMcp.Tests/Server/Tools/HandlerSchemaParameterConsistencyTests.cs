using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Newtonsoft.Json.Linq;
using Xunit;

namespace RvtMcp.Tests
{
    /// <summary>
    /// The wire command of a server tool is described twice: the server shell builds a request object
    /// and the plug-in handler's <c>ParametersSchema</c> documents the keys it accepts and
    /// <c>Execute</c> reads. When the two disagree the call still succeeds — the handler reads a key
    /// nobody sent — so the tool reports success and changes nothing. That is how
    /// <c>revit_set_view_crop</c> answered <c>bounds_updated:false</c> for a <c>bounds</c> object while
    /// its schema declared only <c>bounds_json</c>.
    ///
    /// The scan reads both sides from source:
    ///   * every literal key a handler's <c>Execute</c> reads from the request it parsed;
    ///   * every key a server shell puts on the wire for that command;
    ///   * the keys the handler's <c>ParametersSchema</c> declares.
    /// A read or a wire key that the schema does not declare is a disagreement. Keys are compared the
    /// way <c>ToolArgumentGuard</c> matches names (without '_'/'-', case-insensitive), because the shells
    /// map camelCase parameters to the handler's snake_case keys on purpose. Pre-existing disagreements
    /// are listed in <see cref="Debt"/>; that list may only shrink.
    /// </summary>
    public sealed class HandlerSchemaParameterConsistencyTests
    {
        // Pre-existing disagreements this test found, kept as a debt ledger. Remove an entry when the
        // handler and its server shell are brought into agreement; never add one for new code.
        private static readonly Dictionary<string, string> Debt = new Dictionary<string, string>(StringComparer.Ordinal)
        {
        };

        [Fact]
        public void The_scan_actually_compares_a_meaningful_number_of_handlers()
        {
            // Guards against the scanner silently matching nothing (a renamed helper, a moved folder),
            // which would let a real disagreement through unnoticed.
            var compared = Scan().Select(f => f.Subject).Distinct().Count();
            var examined = WireKeysByCommand(RepoRoot()).Count;
            Assert.True(examined >= 100, "Only " + examined + " wire commands were read from the server tools.");
            Assert.True(compared < examined, "Every examined handler reported a disagreement, which is implausible.");
        }

        [Fact]
        public void No_new_schema_or_wire_disagreements()
        {
            var findings = Scan().Where(f => !Debt.ContainsKey(f.Subject)).ToList();
            Assert.True(findings.Count == 0,
                "Handler schema and server wire keys disagree:" + Environment.NewLine +
                string.Join(Environment.NewLine, findings.Select(f => "  " + f.Subject + ": " + f.Reason)));
        }

        [Fact]
        public void The_debt_ledger_only_lists_disagreements_that_still_exist()
        {
            var subjects = new HashSet<string>(Scan().Select(f => f.Subject), StringComparer.Ordinal);
            var stale = Debt.Keys.Where(key => !subjects.Contains(key)).ToList();
            Assert.True(stale.Count == 0,
                "These entries no longer disagree and must be removed from the debt ledger: " + string.Join(", ", stale));
        }

        [Fact]
        public void Set_view_crop_declares_sends_and_reads_the_same_bounds_keys()
        {
            // The reported defect, pinned directly: bounds is the object shape, bounds_json its older
            // spelling, and the handler reads both. Before the fix the schema and the reads named
            // different keys, which is what let a bounds object report success without moving the crop.
            var handler = ReadHandler("SetViewCropHandler.cs");
            var schema = JObject.Parse(PropertyExpression(handler, "ParametersSchema"));
            var declared = ((JObject)schema["properties"]).Properties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

            Assert.Contains("bounds", declared);
            Assert.Contains("bounds_json", declared);
            Assert.Contains("bounds", ReadKeys(handler));
            Assert.Contains("bounds_json", ReadKeys(handler));

            // And the shell sends the bounds key the handler reads.
            var wire = WireKeysForCommand(RepoRoot(), "set_view_crop");
            Assert.Contains("bounds", wire);
        }

        private sealed record Finding(string Subject, string Reason);

        private static IEnumerable<Finding> Scan()
        {
            var root = RepoRoot();
            var wireByCommand = WireKeysByCommand(root);
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src", "shared", "Handlers"), "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(path);
                if (!text.Contains("ParametersSchema", StringComparison.Ordinal)) continue;

                var name = CommandName(text);
                if (name == null) continue;

                var schemaText = PropertyExpression(text, "ParametersSchema");
                if (schemaText == null) continue;
                var declared = SchemaProperties(schemaText);
                if (declared == null) continue; // a schema built elsewhere (SurveyContract) is not judged here

                var declaredNames = new HashSet<string>(declared.Select(Normalize), StringComparer.Ordinal);
                var subject = name + " (" + Path.GetFileName(path) + ")";

                foreach (var key in ReadKeys(text).Where(k => !declaredNames.Contains(Normalize(k))).OrderBy(k => k, StringComparer.Ordinal))
                    yield return new Finding(subject, "Execute reads '" + key + "' but ParametersSchema does not declare it");

                if (wireByCommand.TryGetValue(name, out var wire))
                    foreach (var key in wire.Where(k => !declaredNames.Contains(Normalize(k))).OrderBy(k => k, StringComparer.Ordinal))
                        yield return new Finding(subject, "the server sends '" + key + "' but ParametersSchema does not declare it");
            }
        }

        /// <summary>
        /// The literal property names each server shell puts in the params object it sends, keyed by the
        /// wire command. Only the object built for CallAsync/CallWithParamsAsync is read; timeout
        /// arguments and server-local tools are not wire keys.
        /// </summary>
        private static Dictionary<string, HashSet<string>> WireKeysByCommand(string root)
        {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "src", "server", "Tools"), "*.cs"))
            {
                var rootNode = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetRoot();
                foreach (var invocation in rootNode.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (invocation.Expression is not MemberAccessExpressionSyntax access) continue;
                    var called = access.Name.Identifier.ValueText;
                    if (called != "CallAsync" && called != "CallWithParamsAsync") continue;
                    if (invocation.ArgumentList.Arguments.Count < 2) continue;
                    if (invocation.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax literal
                        || !literal.IsKind(SyntaxKind.StringLiteralExpression)) continue;
                    var command = literal.Token.ValueText;

                    // The params object is the second argument, or the returned anonymous object inside
                    // the CallWithParamsAsync lambda.
                    var second = invocation.ArgumentList.Arguments[1].Expression;
                    var objectCreation = second as AnonymousObjectCreationExpressionSyntax
                        ?? second.DescendantNodes().OfType<AnonymousObjectCreationExpressionSyntax>().LastOrDefault();
                    if (objectCreation == null) continue;

                    var keys = objectCreation.Initializers.Select(PropertyName).Where(k => k != null).ToHashSet(StringComparer.Ordinal);
                    if (keys.Count == 0) continue;
                    map[command] = keys;
                }
            }
            return map;
        }

        private static HashSet<string> WireKeysForCommand(string root, string command)
            => WireKeysByCommand(root).TryGetValue(command, out var keys) ? keys : new HashSet<string>(StringComparer.Ordinal);

        private static string PropertyName(AnonymousObjectMemberDeclaratorSyntax initializer)
        {
            if (initializer.NameEquals != null) return initializer.NameEquals.Name.Identifier.ValueText;
            return initializer.Expression is IdentifierNameSyntax identifier ? identifier.Identifier.ValueText : null;
        }

        private static string Normalize(string name) => name.Replace("_", "").Replace("-", "").ToLowerInvariant();

        private static string CommandName(string text)
        {
            var match = Regex.Match(text, @"public\s+string\s+Name\s*=>\s*""(?<name>[a-z0-9_]+)""");
            return match.Success ? match.Groups["name"].Value : null;
        }

        /// <summary>The source of a property's expression body, with adjacent string literals concatenated.</summary>
        private static string PropertyExpression(string text, string property)
        {
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            var declaration = root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
                .FirstOrDefault(p => p.Identifier.ValueText == property);
            var expression = declaration?.ExpressionBody?.Expression;
            if (expression == null) return null;
            if (expression is not LiteralExpressionSyntax && expression is not BinaryExpressionSyntax) return expression.ToString();
            return string.Concat(expression.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>()
                .Select(l => l.Token.ValueText));
        }

        private static HashSet<string> SchemaProperties(string schemaText)
        {
            try
            {
                var schema = JObject.Parse(schemaText);
                if (schema["properties"] is not JObject properties) return null;
                return properties.Properties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// The literal keys an Execute reads from the request object it parsed from <c>paramsJson</c>:
        /// <c>req["key"]</c>, <c>req.Value&lt;T&gt;("key")</c> and the same on a local aliasing the
        /// request. Reads on response objects the handler builds are not request parameters and are not
        /// counted; a key built at run time is not visible here and is not judged.
        /// </summary>
        private static HashSet<string> ReadKeys(string text)
        {
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            var requestNames = root.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .Where(d => d.Initializer?.Value is InvocationExpressionSyntax call
                    && call.ToString().Contains("JObject.Parse", StringComparison.Ordinal)
                    && call.ToString().Contains("paramsJson", StringComparison.Ordinal))
                .Select(d => d.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var declarator in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
                if (declarator.Initializer?.Value is IdentifierNameSyntax alias && requestNames.Contains(alias.Identifier.ValueText))
                    requestNames.Add(declarator.Identifier.ValueText);

            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in root.DescendantNodes().OfType<ElementAccessExpressionSyntax>())
                if (element.Expression is IdentifierNameSyntax target && requestNames.Contains(target.Identifier.ValueText)
                    && element.ArgumentList.Arguments.Count == 1
                    && element.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax literal
                    && literal.IsKind(SyntaxKind.StringLiteralExpression))
                    keys.Add(literal.Token.ValueText);
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax access) continue;
                if (access.Expression is not IdentifierNameSyntax target || !requestNames.Contains(target.Identifier.ValueText)) continue;
                var called = access.Name.Identifier.ValueText;
                if (called != "Value" && called != "ValueOrDefault" && called != "SelectToken") continue;
                if (invocation.ArgumentList.Arguments.Count == 0) continue;
                if (invocation.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax literal
                    && literal.IsKind(SyntaxKind.StringLiteralExpression))
                    keys.Add(literal.Token.ValueText);
            }
            return keys;
        }

        private static string ReadHandler(string name, [CallerFilePath] string testFile = "")
            => File.ReadAllText(Directory.EnumerateFiles(
                Path.Combine(RepoRoot(testFile), "src", "shared", "Handlers"), name, SearchOption.AllDirectories).Single());

        private static string RepoRoot([CallerFilePath] string testFile = "")
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(testFile)!);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "RvtMcp.sln")))
                dir = dir.Parent;
            return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
        }
    }
}
