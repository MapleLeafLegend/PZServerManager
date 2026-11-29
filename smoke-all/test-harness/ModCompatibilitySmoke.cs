using System.IO;
using System.Reflection;
using PZServerManager;

internal static partial class Program
{
    private static void VerifyModCompatibilityFlow()
    {
        var settings = (ServerSettings)Field("settings").GetValue(window)!;
        var version = Path.Combine(settings.InstallDirectory, "steamapps", "workshop", "content", "108600",
            "80008", "mods", "FixtureMod", "42");
        var media = Path.Combine(version, "media");
        var serverJava = Path.Combine(media, "java", "server");
        var clientJava = Path.Combine(media, "java", "client");
        Directory.CreateDirectory(serverJava);
        Directory.CreateDirectory(clientJava);
        var jar = Path.Combine(serverJava, "fixture.jar");
        File.WriteAllText(jar, "mock jar bytes; this is not executable");
        File.WriteAllText(Path.Combine(clientJava, "client.jar"), "mock client jar bytes");
        File.WriteAllText(Path.Combine(version, "mod.info"), """
            id=FixtureMod
            name=Fixture Mod
            javaJarFile=media/java/client/client.jar
            javaJarFile2=media/java/server/fixture.jar
            ZBVersionMin2=3.0.0
            javaJarFile3=../outside.jar
            """);
        File.WriteAllText(Path.Combine(media, "sandbox-options.txt"), """
            VERSION = 1,
            /* This is not an option: option Ignored.Field { type = boolean, default = true, } */
            option FixtureMod.Mode { type = enum, numValues = 3, default = 1, translation = FixtureMode, }
            option FixtureMod.Enabled { type = boolean, default = true, }
            option FixtureMod.Limit { type = integer, min = 1, max = 8, default = 4, }
            option FixtureMod.Text { type = string, default = "sample, value", }
            option FixtureMod.Rate { type = double, min = 0.1, max = 5, default = 1.5, }
            """);
        var english = Path.Combine(media, "lua", "shared", "Translate", "EN");
        Directory.CreateDirectory(english);
        File.WriteAllText(Path.Combine(english, "Sandbox.json"), """{"Sandbox_FixtureMode":"Fixture Mode","Sandbox_FixtureMode_option2":"Second"}""");
        var managed = (List<string>)Field("managedWorkshopIds").GetValue(window)!;
        if (!managed.Contains("80008")) managed.Add("80008");
        Invoke("FindInstalledModEntries", managed.ToArray(), false);
        var entries = (List<ModEntry>)Field("resolvedModEntries").GetValue(window)!;
        var entry = entries.Single(item => item.ModId == "FixtureMod");
        entry.Enabled = true;
        Assert((bool)Invoke("ApplyResolvedMods", false, false)!, "Could not apply mock mod.");
        var rows = (List<ConfigValueRow>)Field("featuredSandboxRows").GetValue(window)!;
        var declared = rows.Where(row => row.Category == "FixtureMod").ToList();
        var mode = declared.Single(row => row.Key == "FixtureMod.Mode");
        Assert(declared.Count == 5 && mode.CurrentValue == "1" && mode.DefaultValue == "1" &&
            mode.DisplayName == "Fixture Mode" && mode.LocalizedAllowedRange.Contains("2=Second"),
            "Mod schema or its translation did not load before launch.");
        mode.CurrentValue = "2";
        declared.Single(row => row.Key == "FixtureMod.Limit").CurrentValue = "8";
        Invoke("RefreshModSandboxSchema", true);
        Assert(rows.Single(row => row.Key == "FixtureMod.Mode").CurrentValue == "2",
            "Rescanning lost the pending mod setting.");
        Assert((bool)Invoke("UiToSettings", false)!, "Fixture manager input was invalid.");
        Field("explicitConfigWriteAuthorized").SetValue(window, true);
        try { Invoke("WriteServerConfig"); }
        finally { Field("explicitConfigWriteAuthorized").SetValue(window, false); }
        var sandbox = File.ReadAllText(Path.Combine(settings.DataDirectory, "Server", settings.ServerName + "_SandboxVars.lua"));
        Assert(sandbox.Contains("FixtureMod = {") && sandbox.Contains("Mode = 2,") &&
            sandbox.Contains("Limit = 8,") && !sandbox.Contains("Rate = 1.5,") &&
            sandbox.Contains("TestHarnessMod = {"), "Sandbox did not preserve old settings and write only the two changed keys.");
        Assert((bool)Invoke("TryLoadExistingConfig", true)! &&
            rows.Single(row => row.Key == "FixtureMod.Mode").CurrentValue == "2",
            "Newly inserted mod settings did not load from disk.");

        var runtime = typeof(MainWindow).Assembly.GetType("PZServerManager.ServerJavaRuntime")!;
        object? Call(string name, params object[] args) => runtime.GetMethod(name, Flags)!.Invoke(null, args);
        var jars = ((System.Collections.IEnumerable)Call("Inspect", entry)!).Cast<object>().ToList();
        object? Value(object item, string property) => item.GetType().GetProperty(property)!.GetValue(item);
        Assert(jars.Count == 3 && Equals(Value(jars[0], "Side"), "Client") &&
            Value(jars[0], "Hash") == null && Equals(Value(jars[1], "Side"), "Server") &&
            Value(jars[1], "Hash") != null && Value(jars[2], "FilePath") == null,
            "JAR side or path validation did not match the declarations.");
        var config = (string)Call("ConfigFolder", settings.DataDirectory, settings.ServerName)!;
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "mod_approvals.json"), """{"otherData":true,"mods":{}}""");
        Call("RecordDecision", config, jars[1], true);
        var approvals = Call("ReadApprovals", config)!;
        Assert((bool)Call("IsApproved", approvals, jars[1])! && approvals.ToString()!.Contains("otherData"),
            "Approval was not saved without dropping existing fields.");
        File.AppendAllText(jar, "changed");
        var updated = ((System.Collections.IEnumerable)Call("Inspect", entry)!).Cast<object>().ElementAt(1);
        Assert(!(bool)Call("IsApproved", approvals, updated)!, "A changed JAR inherited an old approval.");
        Call("RecordDecision", config, updated, false);
        File.WriteAllText(Path.Combine(settings.InstallDirectory, "ZombieBuddy.jar"), "fake framework jar");
        File.WriteAllText(Path.Combine(settings.InstallDirectory, "zbNative.dll"), "fake framework dll");
        Call("Trust", config, Call("FingerprintFramework", settings.InstallDirectory)!);
        var args = (string)Call("BuildAgentOption", settings.InstallDirectory, config, "java -version",
            new string[] { "-Dtest=true" })!;
        Assert(args.StartsWith("\"-agentpath:") && args.Contains("policy=deny-new,frontend=console") &&
            !args.Contains(" --"), "Managed agent option was not safe for a headless JVM.");
        File.AppendAllText(Path.Combine(settings.InstallDirectory, "ZombieBuddy.jar"), "updated");
        var launch = Path.Combine(settings.InstallDirectory, "StartServer64.bat");
        var preflight = windowType.GetMethod("TryPrepareServerJava", Flags)!;
        Assert(!(bool)preflight.Invoke(window, new object[] { launch, false, "" })!,
            "Updated framework was not blocked by the non-interactive preflight.");
        Call("Disable", config);
        Assert((bool)preflight.Invoke(window, new object[] { launch, false, "" })!,
            "Disabled framework prevented the normal server startup.");
        Console.WriteLine("MOD_COMPATIBILITY_PASS");
    }
}
