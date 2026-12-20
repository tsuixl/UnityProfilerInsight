using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Models;
using Tsui.ProfilerInsight.Settings;

namespace Tsui.ProfilerInsight.Tests.AI
{
    internal sealed class ProjectSourceAccessTests
    {
        private string temporaryDirectory;
        private string root;
        private ProjectSourceAccess access;

        [SetUp]
        public void SetUp()
        {
            temporaryDirectory = Path.Combine(Path.GetTempPath(), "ProfilerInsight-" + Guid.NewGuid().ToString("N"));
            root = Path.Combine(temporaryDirectory, "Project");
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            access = new ProjectSourceAccess(root);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(temporaryDirectory, recursive: true);
        }

        [TestCase("../Secret.cs")]
        [TestCase("Assets/../../Secret.cs")]
        [TestCase("Assets/../Assets/Secret.cs")]
        [TestCase("Assets/.. /Secret.cs")]
        [TestCase("/Assets/Secret.cs")]
        [TestCase("C:/Assets/Secret.cs")]
        [TestCase("C:Assets/Secret.cs")]
        [TestCase(@"\\host\Assets\Secret.cs")]
        [TestCase(@"\Assets\Secret.cs")]
        [TestCase(@"C:\Assets\Secret.cs")]
        [TestCase(@"..\Secret.cs")]
        [TestCase(@"Assets\..\..\Secret.cs")]
        public void NonProjectRelativePathsAreRejected(string path)
        {
            File.WriteAllText(Path.Combine(temporaryDirectory, "Secret.cs"), "confidential");
            Write("Assets/Secret.cs", "confidential");
            Assert.That(access.ReadFile(path), Does.StartWith("Error:").And.Not.Contain("confidential"));
            Assert.That(access.Search("confidential", path), Does.StartWith("Error:").And.Not.Contain("confidential"));
            Assert.That(access.ListDirectory(path), Does.StartWith("Error:").And.Not.Contain("confidential"));
        }

        [Test]
        public void BackslashPathsAreTreatedAsSeparators()
        {
            Write("Assets/Scripts/Foo.cs", "Match");
            Assert.That(access.ReadFile(@"Assets\Scripts\Foo.cs"), Is.EqualTo("Assets/Scripts/Foo.cs (1 lines)\n1: Match\n"));
            Assert.That(access.ListDirectory(@"Assets\Scripts"), Is.EqualTo("Assets/Scripts/Foo.cs\n"));
            Assert.That(access.ListDirectory(@"Assets\Scripts\"), Is.EqualTo("Assets/Scripts/Foo.cs\n"));
            Assert.That(access.Search("Match", @"Assets\Scripts"), Is.EqualTo("Assets/Scripts/Foo.cs:1: Match\n"));
            Assert.That(access.Search("Match", @"Assets\Scripts\Foo.cs"), Is.EqualTo("Assets/Scripts/Foo.cs:1: Match\n"));
        }

        [Test]
        public void DotFilesAndDirectoriesAreInvisible()
        {
            Write("Assets/.hidden/Secret.cs", "confidential");
            Write("Assets/.env", "confidential");
            Write(".git/config", "confidential");
            Assert.That(access.ListDirectory(), Does.Not.Contain(".git"));
            Assert.That(access.ListDirectory("Assets"), Is.EqualTo("No visible entries."));
            Assert.That(access.ListDirectory("Assets/.hidden"), Does.StartWith("Error:"));
            foreach (var path in new[] { "Assets/.hidden/Secret.cs", "Assets/.env", ".git/config" })
            {
                Assert.That(access.ReadFile(path), Does.StartWith("Error:").And.Not.Contain("confidential"));
                Assert.That(access.Search("confidential", path), Does.StartWith("Error:").And.Not.Contain("confidential"));
            }
            Assert.That(access.Search("confidential"), Is.EqualTo("No matches found."));
            Assert.That(access.Search("confidential", "."), Is.EqualTo("No matches found."));
        }

        [Test]
        public void PathsAndDirectoryResultsAreProjectRelative()
        {
            Write("Assets/Scripts/Example.CS", "content");
            Write("Assets/Effect.shader", "shader");
            Write("Assets/texture.png", "listed");
            Write("Assets/.hidden/Example.cs", "ignored");
            Write("Assets/Samples~/Example.cs", "listed");
            Assert.That(access.ProjectRoot, Is.EqualTo(root));
            var absolutePath = Path.Combine(root, "Assets", "Effect.shader");
            Assert.That(access.ReadFile(absolutePath), Does.StartWith("Error:").And.Not.Contain("shader\n"));
            Assert.That(access.Search("shader", absolutePath), Does.StartWith("Error:").And.Not.Contain("shader\n"));
            Assert.That(access.ReadFile("./Assets/Scripts/Example.CS"), Is.EqualTo("Assets/Scripts/Example.CS (1 lines)\n1: content\n"));
            Assert.That(access.ListDirectory("Assets/").Split('\n').Where(line => line.Length != 0),
                Is.EquivalentTo(new[] { "Assets/Scripts/", "Assets/Effect.shader", "Assets/texture.png", "Assets/Samples~/" }));
        }

        [TestCase("ProjectSettings", "ProjectSettings.asset")]
        [TestCase("Library/PackageCache/com.example", "Script.cs")]
        [TestCase("Packages/Documentation~", "Guide.md")]
        [TestCase("Docs/Nested", "README")]
        [TestCase("Docs/Nested", "Settings.custom")]
        public void ListsAndReadsTextAnywhereWithinProject(string directory, string file)
        {
            var path = directory + "/" + file;
            Write(path, "content");
            Assert.That(access.ListDirectory(directory), Is.EqualTo(path + "\n"));
            Assert.That(access.ReadFile(path), Is.EqualTo(path + " (1 lines)\n1: content\n"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(".")]
        public void ListsProjectRoot(string path)
        {
            Write("README.md", "content");
            Assert.That(access.ListDirectory(path).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries),
                Is.EquivalentTo(new[] { "Assets/", "Packages/", "README.md" }));
        }

        [Test]
        public void ListsAtMostOneThousandEntries()
        {
            for (var i = 0; i < 1001; i++)
                Write($"Assets/Source{i}.cs", string.Empty);
            var listing = access.ListDirectory("Assets");
            Assert.That(listing.Split('\n').Count(line => line.EndsWith(".cs", StringComparison.Ordinal)), Is.EqualTo(1000));
            Assert.That(listing, Does.EndWith("More entries omitted."));
        }

        [Test]
        public void SearchIsCaseInsensitiveLiteralAndCanBeScoped()
        {
            Write("Assets/Scripts/Example.cs", "\n  [FoO]  \n");
            Write("Assets/Outside.cs", "[foo]");
            Write("Assets/Scripts/Other.cs", "foo");
            Write("Packages/Shader.hlsl", "[foo]");
            const string match = "Assets/Scripts/Example.cs:2: [FoO]\n";
            Assert.That(access.Search("[foo]", "Assets/Scripts"), Is.EqualTo(match));
            Assert.That(access.Search("[foo]", "Assets/Scripts/Example.cs"), Is.EqualTo(match));
            Assert.That(access.Search("[foo]"), Does.Contain(match).And.Contain("Packages/Shader.hlsl:1: [foo]"));
        }

        [Test]
        public void SearchTraversesDefaultRootsInOrderAndIncludesUnityText()
        {
            Write("Assets/Scripts/Nested/A.cs", "Match");
            Write("Packages/P.json", "Match");
            Write("ProjectSettings/Settings.txt", "Match");
            Write("Library/PackageCache/com.example/C.cs", "Match");
            Write("Assets/A.cs.meta", "Match");
            Write("Assets/Texture.PNG", "Match");
            Write("Assets/Assembly.dll", "Match");
            Write("Assets/Profile.raw", "Match");
            Write("Assets/Resource.asset", "Match");
            Write("Assets/Resource.prefab", "Match");
            Write("Packages/Samples~/S.cs", "Match");
            Write("Docs/Other.md", "Match");
            var lines = access.Search("Match").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var assetMatches = new[] { "Assets/Scripts/Nested/A.cs:1: Match", "Assets/A.cs.meta:1: Match",
                "Assets/Resource.asset:1: Match", "Assets/Resource.prefab:1: Match" };
            Assert.That(lines.Take(4), Is.EquivalentTo(assetMatches));
            Assert.That(lines.Skip(4).Take(2), Is.EquivalentTo(new[] { "Packages/P.json:1: Match", "Packages/Samples~/S.cs:1: Match" }));
            Assert.That(lines.Skip(6), Is.EqualTo(new[] { "ProjectSettings/Settings.txt:1: Match",
                "Library/PackageCache/com.example/C.cs:1: Match" }));
            Assert.That(access.Search("Match", "Assets").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries),
                Is.EquivalentTo(assetMatches));
            Assert.That(access.Search("Match", "Docs"), Is.EqualTo("Docs/Other.md:1: Match\n"));
        }

        [TestCase("Assets/Resource.prefab")]
        [TestCase("ProjectSettings/Settings.asset")]
        public void ExplicitFileSearchIncludesUnitySerializedFiles(string path)
        {
            Write(path, "Match");
            Assert.That(access.Search("Match", path), Is.EqualTo(path + ":1: Match\n"));
        }

        [Test]
        public void SearchLimitsMatchesAndLineLength()
        {
            var matchedLine = "Hit " + new string('x', 250);
            Write("Assets/Many.cs", string.Join("\n", Enumerable.Repeat(matchedLine, 101)));
            var lines = access.Search("hit").Split('\n');
            Assert.That(lines, Has.Length.EqualTo(101));
            Assert.That(lines[0], Is.EqualTo("Assets/Many.cs:1: " + matchedLine.Substring(0, 200)));
            Assert.That(lines[99], Does.StartWith("Assets/Many.cs:100: "));
            Assert.That(lines[100], Does.Contain("More matches").And.Contain("Narrow the path"));
        }

        [Test]
        public void ReadsUtf8BomAndPaginatesAtDefaultAndMaximumLineCounts()
        {
            const string path = "Assets/Many.cs";
            Write(path, string.Join("\n", Enumerable.Range(1, 2100).Select(line => $"Value {line}")),
                new UTF8Encoding(true));

            Assert.That(access.ReadFile(path), Does.StartWith("Assets/Many.cs (2100 lines)\n1: Value 1\n")
                .And.EndWith("500: Value 500\nMore lines available. Continue from line 501."));
            Assert.That(access.ReadFile(path, 2, int.MaxValue), Does.StartWith("Assets/Many.cs (2100 lines)\n2: Value 2\n")
                .And.EndWith("2001: Value 2001\nMore lines available. Continue from line 2002."));
            Assert.That(access.ReadFile(path, 2002), Does.StartWith("Assets/Many.cs (2100 lines)\n2002: Value 2002\n")
                .And.EndWith("2100: Value 2100\n"));
            Assert.That(access.ReadFile(path, int.MaxValue), Is.EqualTo("Assets/Many.cs (2100 lines)\n"));
        }

        [Test]
        public void LargeTextCanBeReadInPagesAndSearchedPastTheFirstMegabyte()
        {
            const string path = "Assets/Large.txt";
            var longLine = new string('x', 3072);
            Write(path, string.Join("\n", Enumerable.Repeat(longLine, 1024)) + "\nNeedle\n");

            Assert.That(access.ReadFile(path, 1, 1), Is.EqualTo("Assets/Large.txt (1025 lines)\n1: " +
                new string('x', 2000) + " … (line truncated)\nMore lines available. Continue from line 2."));
            Assert.That(access.ReadFile(path, 1025), Is.EqualTo("Assets/Large.txt (1025 lines)\n1025: Needle\n"));
            Assert.That(access.Search("Needle"), Is.EqualTo("Assets/Large.txt:1025: Needle\n"));
        }

        [Test]
        public void CountsMixedLineEndingsAcrossBuffersAndSearchesPastTheDisplayedPrefix()
        {
            const string path = "Assets/Mixed.txt";
            Write(path, new string('x', 4095) + "\r\n\r\nNeedle\rNext\n");

            Assert.That(access.ReadFile(path, 2), Is.EqualTo("Assets/Mixed.txt (4 lines)\n2: \n3: Needle\n4: Next\n"));
            Assert.That(access.Search("xxxxx", path), Is.EqualTo("Assets/Mixed.txt:1: " + new string('x', 200) + "\n"));

            Write(path, new string('x', 4095) + "Needle\n");
            Assert.That(access.Search("Needle", path), Is.EqualTo("Assets/Mixed.txt:1: " + new string('x', 200) + "\n"));
        }

        [Test]
        public void ProbeRejectsNulBytesAndDecodingKeepsAsciiInLegacyText()
        {
            const string legacy = "Assets/Legacy.cs";
            var bytes = new byte[] { 0xd6, 0xd0, 0xce, 0xc4, (byte)' ' };
            File.WriteAllBytes(Path.Combine(root, legacy), bytes.Concat(Encoding.ASCII.GetBytes("class Foo {}")).ToArray());
            Write("Assets/Nul.txt", "secret\0value");

            Assert.That(access.ReadFile(legacy), Does.Contain("class Foo {}"));
            Assert.That(access.Search("class Foo", legacy), Does.StartWith("Assets/Legacy.cs:1: ").And.Contain("class Foo {}"));
            Assert.That(access.ReadFile("Assets/Nul.txt"), Does.StartWith("Error:").And.Contain("not a text file").And.Not.Contain("secret"));
            Assert.That(access.Search("secret", "Assets/Nul.txt"), Does.StartWith("Error:").And.Not.Contain("secret"));
            Assert.That(access.Search("secret"), Is.EqualTo("No matches found."));
        }

        [Test]
        public void RepeatedCallsHaveNoSharedOperationOrCharacterLimit()
        {
            Write("Assets/Example.cs", string.Join("\n", Enumerable.Repeat(new string('x', 100), 200)));
            for (var i = 0; i < 80; i++)
                Assert.That(access.ReadFile("Assets/Example.cs"), Does.StartWith("Assets/Example.cs (200 lines)")
                    .And.Contain("\n200: "));
            Assert.That(access.Search("xxx"), Does.StartWith("Assets/Example.cs:1: "));
            Assert.That(access.ListDirectory("Assets"), Is.EqualTo("Assets/Example.cs\n"));
        }

        [Test]
        public void CancelsScanningALargeUnmatchedFile()
        {
            const string path = "Assets/Large.txt";
            Write(path, string.Concat(Enumerable.Repeat("int count = 0;\n", 250000)));
            using var cancellation = new CancellationTokenSource();
            cancellation.CancelAfter(1);

            Assert.Throws<OperationCanceledException>(() => access.Search("not present", path, cancellation.Token));
        }

        [Test]
        public void OperationsObserveCancellation()
        {
            var canceled = new CancellationToken(true);
            Assert.Throws<OperationCanceledException>(() => access.Search("x", cancellation: canceled));
            Assert.Throws<OperationCanceledException>(() => access.ReadFile("Assets/Example.cs", cancellation: canceled));
            Assert.Throws<OperationCanceledException>(() => access.ListDirectory("Assets", canceled));
            Assert.Throws<OperationCanceledException>(() => SourceExcerpts.Build(new FrameAnalysis(), access, canceled));
        }

        [Test]
        public void SourceToolsShareDefinitionsAndDispatchJsonArguments()
        {
            Write("Assets/Example.cs", string.Join("\n", Enumerable.Range(1, 201).Select(line => $"Value {line}")));
            var functions = JsonFields.ReadArray(SourceTools.OpenAIToolsJson).Select(item =>
                JsonFields.ReadObject(JsonFields.ReadObject(item)["function"])).ToArray();
            var names = functions.Select(function => JsonFields.ReadString(function["name"]));
            Assert.That(names, Is.EqualTo(new[] { "search_code", "read_file", "list_directory" }));
            foreach (var function in functions)
                Assert.That(JsonFields.ReadString(function["description"]), Does.Contain("Text files anywhere within the project root")
                    .And.Contain("project-relative").And.Contain("Assets/Scripts/Foo.cs"));
            Assert.That(JsonFields.ReadString(functions[0]["description"]), Does.Contain("If path is omitted, search Assets/, Packages/, " +
                "ProjectSettings/, and Library/PackageCache/").And.Contain("up to 100 matches"));
            Assert.That(JsonFields.ReadString(functions[1]["description"]), Does.Contain("Defaults to 500 lines")
                .And.Contain("up to 2000 lines").And.Contain("Use start_line"));
            Assert.That(JsonFields.ReadString(functions[2]["description"]), Does.Contain("If path is omitted, list the project root"));
            var listSchema = JsonFields.ReadObject(functions[2]["parameters"]);
            Assert.That(listSchema.ContainsKey("required"), Is.False);
            Assert.That(JsonFields.ReadObject(listSchema["properties"]).ContainsKey("path"), Is.True);
            Assert.That(Execute("search_code", "{\"query\":\"val\\u0075e 201\"}"), Is.EqualTo("Assets/Example.cs:201: Value 201\n"));
            Assert.That(Execute("search_code", "{\"query\":\"201\",\"path\":\"Packages\"}"), Is.EqualTo("No matches found."));
            Assert.That(Execute("read_file", "{\"path\":\"Assets/Example.cs\"}"), Does.Contain("1: Value 1\n")
                .And.EndWith("201: Value 201\n"));
            Assert.That(Execute("read_file", "{\"path\":\"Assets/Example.cs\",\"start_line\":2,\"line_count\":1}"),
                Is.EqualTo("Assets/Example.cs (201 lines)\n2: Value 2\nMore lines available. Continue from line 3."));
            Assert.That(Execute("list_directory", "{\"path\":\"Assets\"}"), Is.EqualTo("Assets/Example.cs\n"));
        }

        [TestCase("{}")]
        [TestCase("{\"path\":null}")]
        [TestCase("{\"path\":\"\"}")]
        public void OptionalListPathUsesProjectRoot(string json)
        {
            Write("README.md", "content");
            Assert.That(Execute("list_directory", json).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries),
                Is.EquivalentTo(new[] { "Assets/", "Packages/", "README.md" }));
        }

        [TestCase("null")]
        [TestCase("\"\"")]
        [TestCase("\" \\t \"")]
        public void EmptyOptionalSearchPathUsesDefaultSearchRoots(string path)
        {
            Write("Assets/Example.cs", "SearchHere");
            Write("Packages/Other.cs", "SearchHere");
            Assert.That(Execute("search_code", "{\"query\":\"SearchHere\",\"path\":" + path + "}"),
                Does.Contain("Assets/Example.cs:1: SearchHere\n").And.Contain("Packages/Other.cs:1: SearchHere\n"));
        }

        [Test]
        public void NullReadBoundsUseTheDefaultStartAndCount()
        {
            Write("Assets/Example.cs", string.Join("\n", Enumerable.Range(1, 501).Select(line => $"Value {line}")));
            Assert.That(Execute("read_file", "{\"path\":\"Assets/Example.cs\",\"start_line\":null,\"line_count\":null}"),
                Does.Contain("1: Value 1\n").And.EndWith("500: Value 500\nMore lines available. Continue from line 501."));
        }

        [TestCase("unknown", "{}")]
        [TestCase("search_code", "{")]
        [TestCase("search_code", "{}")]
        [TestCase("search_code", "{\"query\":null}")]
        [TestCase("search_code", "{\"query\":5}")]
        [TestCase("search_code", "{\"query\":\"Foo\",\"path\":5}")]
        [TestCase("read_file", "{\"path\":null}")]
        [TestCase("read_file", "{\"path\":\"Assets/Example.cs\",\"start_line\":\"2\"}")]
        [TestCase("read_file", "{\"line_count\":1}")]
        [TestCase("list_directory", "[]")]
        [TestCase("list_directory", "{\"path\":5}")]
        public void InvalidToolInputsReturnErrors(string tool, string json)
        {
            Assert.That(Execute(tool, json), Does.StartWith("Error:"));
        }

        [TestCase("Foo.Update()")]
        [TestCase("Game.AI.Foo.Update()")]
        [TestCase("Assembly-CSharp.dll!Game::Foo.Update()")]
        [TestCase("Game.Foo<System.Collections.Generic.List<Game.Data>>+Inner.Update()")]
        [TestCase("Game.Foo\u00601/Inner.Update()")]
        [TestCase("Game.Foo.Update() [Coroutine: MoveNext]")]
        public void ParsesScriptMarkerForms(string marker)
        {
            Assert.That(SourceExcerpts.TryParseMarker(marker, out var type, out var method), Is.True);
            Assert.That(type, Is.EqualTo("Foo"));
            Assert.That(method, Is.EqualTo("Update"));
        }

        [TestCase("Worker")]
        [TestCase("Update()")]
        [TestCase("AI.Update")]
        public void SkipsOtherMarkers(string marker)
        {
            Assert.That(SourceExcerpts.TryParseMarker(marker, out _, out _), Is.False);
            Assert.That(Build(marker), Is.Empty);
        }

        [Test]
        public void IncludesWholeFileAtFourHundredLinesWithHelperMethod()
        {
            Write("Assets/Foo.cs", "class Foo\n{\n    void Update() { Reuse(); }\n    void Reuse() { }\n}\n" +
                string.Join("\n", Enumerable.Repeat("// line", 395)));

            Assert.That(Build("Foo.Update()"), Does.StartWith("--- Assets/Foo.cs (lines 1-400, whole file) for marker \"Foo.Update()\"\n")
                .And.Contain("4:     void Reuse() { }\n").And.EndWith("400: // line\n"));
        }

        [Test]
        public void ExcerptPrefersFileNameAndBalancesBracesIgnoringCommentsAndStrings()
        {
            Write("Assets/Unexpected.cs", "class Foo { }");
            Write("Packages/Foo.cs", "class Foo\n{\n    void Update()\n    {\n        if (enabled)\n        {\n" +
                "            Print(\"}\"); // }\n        }\n    }\n    void Other() { }\n}\n" +
                string.Join("\n", Enumerable.Repeat("// line", 390)));
            var excerpt = Build("Game.Foo.Update() [Coroutine: \"MoveNext\"\n]");
            Assert.That(excerpt, Does.StartWith("--- Packages/Foo.cs (lines 3-9)")
                .And.Contain("marker \"Game.Foo.Update() [Coroutine: \\\"MoveNext\\\"\\u000a]\"")
                .And.Contain("7:             Print").And.EndWith("9:     }\n").And.Not.Contain("Other"));
        }

        [Test]
        public void ExcerptFindsFileNamesInPackageCacheAfterProjectScripts()
        {
            Write("Library/PackageCache/com.example/Foo.cs", "class Foo { }");
            Assert.That(Build("Foo.Update()"), Does.StartWith("--- Library/PackageCache/com.example/Foo.cs"));

            Write("Packages/com.example/Foo.cs", "class Foo { }");
            Assert.That(Build("Foo.Update()"), Does.StartWith("--- Packages/com.example/Foo.cs"));

            Write("Assets/Deep/Scripts/Foo.cs", "class Foo { }");
            Assert.That(Build("Foo.Update()"), Does.StartWith("--- Assets/Deep/Scripts/Foo.cs"));
        }

        [Test]
        public void ExcerptIgnoresDeclarationsInPackageCacheAndDotDirectories()
        {
            Write("Library/PackageCache/com.example/Other.cs", "class Foo { }");
            Write("Assets/.hidden/Foo.cs", "class Foo { }");
            Assert.That(Build("Foo.Update()"), Is.Empty);
        }

        [Test]
        public void FallsBackToTypeDeclarationAndFirstEightyLinesWhenMethodIsMissing()
        {
            Write("Assets/Unexpected.cs", "public struct Foo\n" + string.Join("\n", Enumerable.Repeat("// line", 400)));
            Assert.That(Build("Foo.Missing()"), Does.StartWith("--- Assets/Unexpected.cs (lines 1-80)")
                .And.EndWith("80: // line\n"));
        }

        [Test]
        public void UnresolvedEngineMarkerDoesNotPreventMatchingProjectTypeDeclarations()
        {
            Write("Assets/A.cs", "class spike\n{\n    void Update() { Wrong(); }\n}\n");
            Write("Assets/B.cs", "namespace Game\n{\n    struct Spike\n    {\n        void Update() { Work(); }\n    }\n}\n");
            var frame = new FrameAnalysis
            {
                TopMarkers = new[]
                {
                    new MarkerDelta { Name = "UnityEngine.Camera.Render()", SelfMs = 10 },
                    new MarkerDelta { Name = "Game.Spike.Update()", SelfMs = 5 }
                }
            };

            Assert.That(SourceExcerpts.Build(frame, access, CancellationToken.None),
                Does.StartWith("--- Assets/B.cs (lines 1-7, whole file)").And.Contain("5:         void Update() { Work(); }")
                    .And.Not.Contain("Camera").And.Not.Contain("Wrong"));
        }

        [Test]
        public void FallsBackToMethodWhenWholeFileExceedsRemainingBudget()
        {
            Write("Assets/Foo.cs", "class Foo\n{\n    void Update() { }\n}\n// " + new string('a', 30000));
            Write("Assets/Bar.cs", "class Bar\n{\n    void Update() { Work(); }\n}\n// " + new string('b', 12000));
            var frame = new FrameAnalysis
            {
                TopMarkers = new[]
                {
                    new MarkerDelta { Name = "Foo.Update()", SelfMs = 2 },
                    new MarkerDelta { Name = "Bar.Update()", SelfMs = 1 }
                }
            };

            Assert.That(SourceExcerpts.Build(frame, access, CancellationToken.None),
                Does.StartWith("--- Assets/Foo.cs (lines 1-5, whole file)")
                    .And.Contain("--- Assets/Bar.cs (lines 3-3) for marker \"Bar.Update()\"\n")
                    .And.EndWith("3:     void Update() { Work(); }\n"));
        }

        [Test]
        public void IncludesWholeFileOnlyOnceWhenMultipleHotspotTypesShareIt()
        {
            Write("Assets/Foo.cs", "class Foo\n{\n    void Update() { }\n}\nclass Bar\n{\n    void Render() { }\n}\n");
            var frame = new FrameAnalysis
            {
                TopMarkers = new[]
                {
                    new MarkerDelta { Name = "Bar.Render()", SelfMs = 1 },
                    new MarkerDelta { Name = "Foo.Update()", SelfMs = 2 }
                }
            };

            var excerpt = SourceExcerpts.Build(frame, access, CancellationToken.None);
            Assert.That(excerpt.Split('\n').Where(line => line.StartsWith("---", StringComparison.Ordinal)),
                Is.EqualTo(new[] { "--- Assets/Foo.cs (lines 1-8, whole file) for marker \"Foo.Update()\"" }));
            Assert.That(excerpt, Does.Contain("3:     void Update() { }\n").And.Contain("7:     void Render() { }\n"));
        }

        [Test]
        public void BoundsMethodsAndTotalExcerptSize()
        {
            Write("Assets/Foo.cs", "class Foo\n{\nvoid Update()\n{\n" +
                string.Join("\n", Enumerable.Repeat("Work();", 160)) + "\n}\n}\n" +
                string.Join("\n", Enumerable.Repeat("// line", 235)));
            Assert.That(Build("Foo.Update()"), Does.StartWith("--- Assets/Foo.cs (lines 3-152)")
                .And.EndWith("152: Work();\n"));

            Write("Assets/Foo.cs", "class Foo\n" + new string('x', 45000));

            var excerpt = Build("Foo.Update()");
            Assert.That(SourceExcerpts.MaxLength, Is.EqualTo(40000));
            Assert.That(excerpt.Length, Is.EqualTo(SourceExcerpts.MaxLength));
            Assert.That(excerpt, Does.StartWith("--- Assets/Foo.cs (lines 1-2)"));
            Assert.That(excerpt, Does.EndWith("Source excerpts truncated.\n"));
        }

        [Test]
        public void TakesFiveDistinctTypesInDescendingSelfDeltaOrder()
        {
            var frame = new FrameAnalysis
            {
                TopMarkers = Enumerable.Range(0, 7).Select(index =>
                    new MarkerDelta { Name = $"Game.Class{index}.Update()", SelfMs = index + 1 })
                    .Append(new MarkerDelta { Name = "Class6.Other()", SelfMs = 100 }).ToArray()
            };
            for (var i = 0; i < 7; i++)
                Write($"Assets/Class{i}.cs", $"class Class{i} {{ }}");

            var excerpt = SourceExcerpts.Build(frame, access, CancellationToken.None);
            var selected = excerpt.Split('\n').Where(line => line.StartsWith("---", StringComparison.Ordinal)).ToArray();
            Assert.That(selected, Has.Length.EqualTo(5));
            for (var i = 0; i < selected.Length; i++)
                Assert.That(selected[i], Does.StartWith($"--- Assets/Class{6 - i}.cs"));
        }

        [TestCase(true, true)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        public void ServiceProvidesOneSourceContextOnlyWithSettingAndRoot(bool enabled, bool hasRoot)
        {
            Write("Assets/Foo.cs", "class Foo\n{\nvoid Update() { Work(); }\n}\n");
            var frame = new FrameAnalysis { TopMarkers = new[] { new MarkerDelta { Name = "Foo.Update()", SelfMs = 2 } } };
            AIAnalysisRequest received = null;
            var rootThread = 0;
            var provider = new TestAIProvider
            {
                Analyze = (request, _) =>
                {
                    received = request;
                    return AnalysisTestData.ValidReport;
                }
            };
            var settings = new InsightSettingsValues { aiSourceAccess = enabled };
            using var service = new AIAnalysisService(new[] { provider }, settings.GetAIAnalysisOptions(), () =>
            {
                rootThread = Thread.CurrentThread.ManagedThreadId;
                return hasRoot ? root : null;
            });
            AIAnalysisReport report = null;
            string error = null;
            Assert.That(service.TryStart(AnalysisTestData.CreateRecord(), frame, null,
                (result, message) => { report = result; error = message; }), Is.True);
            AIAnalysisServiceTests.PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);
            Assert.That(error, Is.Null);
            Assert.That(report, Is.Not.Null);
            Assert.That(received, Is.Not.Null);
            Assert.That(received.Timeout, Is.EqualTo(TimeSpan.FromSeconds(300)));
            Assert.That(rootThread, Is.EqualTo(enabled ? Thread.CurrentThread.ManagedThreadId : 0));

            Assert.That(report.UsedSource, Is.EqualTo(enabled && hasRoot));
            if (enabled && hasRoot)
            {
                Assert.That(received.Source.ProjectRoot, Is.EqualTo(root));
                Assert.That(received.Prompt, Does.Contain("Source excerpts:\n--- Assets/Foo.cs (lines 1-4, whole file)")
                    .And.Contain("3: void Update() { Work(); }"));
                Assert.That(received.Schema, Is.EqualTo(AnalysisReportParser.SourceSchema));
            }
            else
            {
                Assert.That(received.Source, Is.Null);
                Assert.That(received.Prompt, Is.EqualTo(AnalysisPrompt.Build(AnalysisTestData.CreateRecord().FrameCount, frame)));
                Assert.That(received.Schema, Is.EqualTo(AnalysisReportParser.Schema));
            }
        }

        [Test]
        public void InvalidUtf8HotspotStillProducesAnExcerpt()
        {
            File.WriteAllBytes(Path.Combine(root, "Assets", "Foo.cs"), new byte[] { 0xc3, 0x28 });
            var frame = new FrameAnalysis { TopMarkers = new[] { new MarkerDelta { Name = "Foo.Update()" } } };
            AIAnalysisRequest received = null;
            var provider = new TestAIProvider
            {
                Analyze = (request, _) =>
                {
                    received = request;
                    return AnalysisTestData.ValidReport;
                }
            };
            using var service = new AIAnalysisService(new[] { provider }, new AIAnalysisOptions(AIChannel.Auto), () => root);
            AIAnalysisReport report = null;
            string error = null;
            Assert.That(service.TryStart(AnalysisTestData.CreateRecord(), frame, null,
                (result, message) => { report = result; error = message; }), Is.True);
            AIAnalysisServiceTests.PumpUntil(() => !service.IsRunning, service.ProcessCallbacks);
            Assert.That(error, Is.Null);
            Assert.That(report.UsedSource, Is.True);
            Assert.That(received.Prompt, Does.Contain("Source excerpts:\n--- Assets/Foo.cs (lines 1-1, whole file)"));
        }

        private string Execute(string tool, string json) => SourceTools.Execute(access, tool, json, CancellationToken.None);

        private string Build(string marker) => SourceExcerpts.Build(new FrameAnalysis
        {
            TopMarkers = new[] { new MarkerDelta { Name = marker, SelfMs = 1 } }
        }, access, CancellationToken.None);

        private void Write(string relative, string contents, Encoding encoding = null)
        {
            var path = Path.Combine(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, contents, encoding ?? new UTF8Encoding(false));
        }
    }
}
