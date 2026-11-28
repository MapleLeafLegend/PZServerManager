using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using PZServerManager;

internal static partial class Program
{
    private static int RunWorkshopImportSmoke()
    {
        try
        {
            using var handler = new FakeWorkshopCollectionServer();
            using var client = new HttpClient(handler);
            var imported = WorkshopImportService.ExpandAsync(
                "900; https://steamcommunity.com/sharedfiles/filedetails/?id=900&x=abc\n1000;1200;" +
                "https://steamcommunity.com/sharedfiles/filedetails/?id=1400", client).GetAwaiter().GetResult();
            Assert(imported.Count == 302 && imported[0] == "1000" && imported[^1] == "1400" &&
                !imported.Contains("900") && !imported.Contains("901") && imported.Contains("1299"),
                "Nested, repeated and mixed imports did not produce the expected ordered mod list.");
            Assert(handler.RequestCount == 3, "Collections must be fetched once and numerics need no request.");
            try
            {
                WorkshopImportService.ParseInput("https://steamcommunity.com.invalid/sharedfiles/filedetails/?id=1");
                throw new InvalidOperationException("Non-Steam URL was accepted.");
            }
            catch (FormatException) { }

            var batch = WorkshopImportService.DownloadCommands(@"C:\Server Folder", imported).ToList();
            Assert(batch.Count == 16 && batch.All(args => args[1] == @"C:\Server Folder" && args[^1] == "+quit") &&
                batch.Sum(args => args.Count(arg => arg == "+workshop_download_item")) == 302,
                "Batch download command count or Windows path handling is incorrect.");

            var root = Directory.CreateTempSubdirectory("pz-workshop-smoke-");
            try
            {
                var content = Path.Combine(root.FullName, "steamapps", "workshop", "content", "108600");
                var present = Path.Combine(content, "1000", "mods", "Core");
                Directory.CreateDirectory(present);
                File.WriteAllText(Path.Combine(present, "mod.info"), "id=Core");
                Directory.CreateDirectory(Path.Combine(content, "1200", "mods"));
                Directory.CreateDirectory(Path.Combine(content, "staging", "mods", "Invalid"));
                Assert(WorkshopImportService.ScanLocal(root.FullName).SequenceEqual(new[] { "1000" }) &&
                    WorkshopImportService.HasDownloadedContent([content], "1000") &&
                    !WorkshopImportService.HasDownloadedContent([content], "1200"),
                    "Local import included staging or an empty Workshop download.");
                File.WriteAllLines(Path.Combine(root.FullName, "export.txt"), WorkshopImportService.ScanLocal(root.FullName));
                Assert(WorkshopImportService.ExpandAsync(File.ReadAllText(Path.Combine(root.FullName, "export.txt")), client)
                    .GetAwaiter().GetResult().SequenceEqual(new[] { "1000" }), "Export did not round-trip.");
            }
            finally { root.Delete(true); }

            var mods = new[]
            {
                new ModEntry { WorkshopId = "1001", ModId = "Patch", SourceFile = "mod.info", Requires = ["Core"] },
                new ModEntry { WorkshopId = "1000", ModId = "Core", SourceFile = "mod.info" },
                new ModEntry { WorkshopId = "1002", ModId = "MissingDependency", SourceFile = "mod.info", Requires = ["Missing"] },
                new ModEntry { WorkshopId = "1003", ModId = "FirstVariant", SourceFile = "mod.info" },
                new ModEntry { WorkshopId = "1003", ModId = "SecondVariant", SourceFile = "mod.info" },
                new ModEntry { WorkshopId = "1004", ModId = "DisabledPreviously", SourceFile = "mod.info" },
                new ModEntry { WorkshopId = "1005", ModId = "Flagged", SourceFile = "mod.info", HasHealthIssue = true }
            };
            var enabled = WorkshopImportService.SelectSafeModIds(mods, ["1000","1001","1002","1003","1005"]);
            Assert(enabled.SetEquals(["Core", "Patch"]), "Auto-enable did not honor dependencies, health or variants.");
            Console.WriteLine("PZ_WORKSHOP_IMPORT_SMOKE_OK");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private sealed class FakeWorkshopCollectionServer : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestCount++;
            var form = await request.Content!.ReadAsStringAsync(token);
            var main = form.EndsWith("=900", StringComparison.Ordinal);
            var nested = form.EndsWith("=901", StringComparison.Ordinal);
            var children = main
                ? Enumerable.Range(1000, 300).Reverse().Select(id =>
                    new { publishedfileid = id.ToString(), filetype = 0, sortorder = id }).ToList()
                : new[] { new { publishedfileid = "1001", filetype = 0, sortorder = 0 },
                          new { publishedfileid = "900", filetype = 2, sortorder = 1 },
                          new { publishedfileid = "1300", filetype = 0, sortorder = 2 } }.ToList();
            if (main) children.Add(new { publishedfileid = "901", filetype = 2, sortorder = 3000 });
            var response = JsonSerializer.Serialize(new
            {
                response = new { collectiondetails = new[] { new { result = main || nested ? 1 : 9, children } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }
}
