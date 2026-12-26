using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using CodexUsage.DailyPanel;

if (args.Length == 2 && args[0] == "--activation-worker")
{
    using var instance = SingleInstanceCoordinator.Acquire(args[1]);
    return !instance.IsPrimary && instance.TryActivateAsync(TimeSpan.FromSeconds(2), processId =>
    {
        Console.WriteLine($"FOREGROUND-TARGET {processId}");
        return false; // The Windows-denial path must still send the show request.
    }).GetAwaiter().GetResult() ? 0 : 1;
}
if (args.Length == 3 && args[0] == "--compare-image-files" &&
    Path.IsPathFullyQualified(args[1]) && Path.IsPathFullyQualified(args[2]))
{
    using var first = SingleInstanceCoordinator.TryOpenImageFile(args[1]);
    using var second = SingleInstanceCoordinator.TryOpenImageFile(args[2]);
    Console.WriteLine(SingleInstanceCoordinator.HaveSameImageFileIdentity(first, second) ? "same" : "different-or-unverified");
    return 0;
}
if (args.Length is not (2 or 4) || args[0] != "--test-root" || !Path.IsPathFullyQualified(args[1]) ||
    (args.Length == 4 && (args[2] != "--apphost-alias" || !Path.IsPathFullyQualified(args[3]))))
{
    Console.Error.WriteLine("Require --test-root <new physical synthetic directory> [--apphost-alias <synthetic apphost>].");
    return 2;
}
var root = args[1];
var apphostAlias = args.Length == 4 ? args[3] : null;
if (Directory.Exists(root)) throw new InvalidOperationException("Test root must be new.");
Directory.CreateDirectory(root);
var passed = 0;
var failed = 0;
void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e.Message); }
}
PanelSettingsStore Store(string name) => new(Path.Combine(root, name));
string Endpoint(string home)
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    using var identity = WindowsIdentity.GetCurrent();
    return "CodexDaily-v2-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.User!.Value + "\n" + DailyOptions.NormalizePath(home).ToUpperInvariant())));
}
void CheckClientReleases(string name, byte[]? reply = null, bool cancelAfterRequest = false)
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    var home = Path.Combine(root, name);
    using var identity = WindowsIdentity.GetCurrent();
    using var server = NamedPipeServerStreamAcl.Create(Endpoint(home), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous, 64, 64, SingleInstanceCoordinator.CreatePipeSecurity(identity.User!), HandleInheritability.None, (PipeAccessRights)0);
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
    using var cancellation = new CancellationTokenSource();
    var peer = Task.Run(async () =>
    {
        await server.WaitForConnectionAsync(budget.Token);
        var request = new byte[9];
        await server.ReadExactlyAsync(request, budget.Token);
        Check(request.AsSpan().SequenceEqual("activate\n"u8), "Client sent an unexpected command.");
        if (cancelAfterRequest) cancellation.Cancel();
        if (reply is not null)
        {
            await server.WriteAsync(reply, budget.Token);
            await server.FlushAsync(budget.Token);
        }
        return await server.ReadAsync(new byte[1], budget.Token);
    });
    using var secondary = SingleInstanceCoordinator.Acquire(home);
    Check(!secondary.IsPrimary, "Synthetic reply fixture did not own the endpoint.");
    var timer = Stopwatch.StartNew();
    Check(!secondary.TryActivateAsync(cancelAfterRequest ? TimeSpan.FromSeconds(2) : TimeSpan.FromMilliseconds(200), cancellation.Token).GetAwaiter().GetResult(), "Unacknowledged activation succeeded.");
    Check(timer.Elapsed < TimeSpan.FromSeconds(3), "Unacknowledged activation exceeded its bound.");
    Check(peer.GetAwaiter().GetResult() == 0, "Client retained the connection after failure.");
    server.Dispose();
    using var replacement = SingleInstanceCoordinator.Acquire(home);
    Check(replacement.IsPrimary, "Failed client or disposed fixture retained endpoint ownership.");
}
void Fixture(string name, string text)
{
    var directory = Path.Combine(root, name);
    Directory.CreateDirectory(directory);
    File.WriteAllText(Path.Combine(directory, "settings.json"), text);
}
Test("missing store defaults without creating a directory", () =>
{
    var result = Store("missing").Load();
    Check(result.Settings == new PanelSettings() && result.Issue is null, "Expected system defaults.");
    Check(!Directory.Exists(Path.Combine(root, "missing")), "Load must not write.");
});
Test("atomic save persists only version theme language and round trips", () =>
{
    var store = Store("roundtrip");
    var settings = new PanelSettings(1, ThemePreference.Dark, LanguagePreference.ZhCN);
    Check(store.Save(settings).Issue is null, "Save failed.");
    Check(store.Load().Settings == settings, "Round trip changed preferences.");
    using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(store.DirectoryPath, "settings.json")));
    Check(document.RootElement.EnumerateObject().Count() == 3, "Unexpected persisted data.");
    Check(!Directory.EnumerateFiles(store.DirectoryPath).Any(p => p.EndsWith(".tmp", StringComparison.Ordinal)), "Temporary file leaked.");
    Check(store.Save(settings with { Theme = ThemePreference.Light }).Issue is null, "Replace failed.");
    Check(store.Load().Settings.Theme == ThemePreference.Light, "Replacement not visible.");
});
Test("corrupt settings produce nonfatal defaults", () =>
{
    Fixture("corrupt", "{broken");
    var result = Store("corrupt").Load();
    Check(result.Issue?.Code == "settings.invalid" && result.Settings == new PanelSettings(), "Missing invalid-settings fallback.");
});
Test("oversized settings are bounded", () =>
{
    Fixture("oversized", new string(' ', 20000));
    Check(Store("oversized").Load().Issue?.Code == "settings.too_large", "Unbounded or wrong oversized result.");
});
Test("future schema is not silently accepted", () =>
{
    Fixture("future", "{\"schemaVersion\":2,\"theme\":\"Dark\",\"language\":\"EnUS\"}");
    Check(Store("future").Load().Issue?.Code == "settings.unsupported_version", "Future schema accepted.");
});
Test("invalid enums and duplicate keys fall back", () =>
{
    Fixture("invalid-enum", "{\"schemaVersion\":1,\"theme\":\"99\",\"language\":\"System\"}");
    Fixture("duplicate", "{\"schemaVersion\":1,\"theme\":\"Dark\",\"theme\":\"Light\",\"language\":\"System\"}");
    Check(Store("invalid-enum").Load().Issue?.Code == "settings.invalid", "Undefined enum accepted.");
    Check(Store("duplicate").Load().Issue?.Code == "settings.invalid", "Duplicate settings accepted.");
});
Test("read-only destination fails nonfatally and preserves old bytes", () =>
{
    var store = Store("readonly");
    Check(store.Save(new PanelSettings()).Issue is null, "Fixture save failed.");
    var path = Path.Combine(store.DirectoryPath, "settings.json");
    var before = File.ReadAllBytes(path);
    File.SetAttributes(path, FileAttributes.ReadOnly);
    try
    {
        var wanted = new PanelSettings(1, ThemePreference.Dark);
        var result = store.Save(wanted);
        Check(result.Issue?.Code == "settings.write_failed" && result.Settings == wanted, "Save failure must retain session choice.");
        Check(before.SequenceEqual(File.ReadAllBytes(path)), "Failed replacement changed old bytes.");
    }
    finally { File.SetAttributes(path, FileAttributes.Normal); }
});
Test("directory occupied by file is a nonfatal write error", () =>
{
    var path = Path.Combine(root, "occupied"); File.WriteAllText(path, "synthetic");
    Check(new PanelSettingsStore(path).Save(new PanelSettings()).Issue?.Code == "settings.write_failed", "Write exception escaped.");
});
Test("locked settings read fails nonfatally", () =>
{
    Fixture("locked", "{}");
    using var handle = new FileStream(Path.Combine(root, "locked", "settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    Check(Store("locked").Load().Issue?.Code == "settings.read_failed", "Locked file was ignored.");
});
Test("legacy demo render snapshot and explicit directories parse", () =>
{
    Check(DailyOptions.TryParse(["--demo", "--snapshot", Path.Combine(root, "demo.json"), "--codex-home", root, "--settings-dir", Path.Combine(root, "prefs")], out var options, out _), "Legacy demo snapshot rejected.");
    Check(options!.Demo && options.SnapshotPath == Path.Combine(root, "demo.json") && options.Home == root, "Legacy values changed.");
    Check(DailyOptions.TryParse(["--render", Path.Combine(root, "demo.png")], out options, out _) && options!.Demo, "Render no longer implies demo.");
});
Test("show opens an interactive panel using the selected home and preferences", () =>
{
    var prefs = Path.Combine(root, "launch-settings");
    Check(DailyOptions.TryParse(["--show", "--codex-home", root, "--settings-dir", prefs], out var panel, out _),
        "A user cannot open the panel directly at startup.");
    Check(panel is { ShowOnStartup: true, Demo: false, RenderPath: null, SnapshotPath: null } && panel.Home == root && panel.SettingsDirectory == prefs,
        "Show changed the launch mode or selected directories.");
    Check(DailyOptions.TryParse(["--demo", "--show"], out var demo, out _) && demo is { Demo: true, ShowOnStartup: true },
        "Demo cannot be opened directly.");
    Check(DailyOptions.TryParse([], out var tray, out _) && !tray!.ShowOnStartup, "Ordinary launch must start in the tray.");
    Check(DailyOptions.HelpText.Contains("--show", StringComparison.Ordinal), "Direct launch is missing from help.");
});
Test("standalone window keeps live root and cannot be combined with tray or export modes", () =>
{
    Check(DailyOptions.TryParse(["--window", "--codex-home", root], out var window, out _)
        && window is { Standalone: true, ShowOnStartup: false, Demo: false } && window.Home == root, "Standalone launch rejected or changed home.");
    Check(DailyOptions.HelpText.Contains("--window", StringComparison.Ordinal), "Window mode missing from help.");
    Check(!DailyOptions.TryParse(["--window", "--show"], out _, out _), "Two launch modes accepted.");
    Check(!DailyOptions.TryParse(["--window", "--snapshot", "out.json"], out _, out _), "Window allowed snapshot.");
    Check(!DailyOptions.TryParse(["--window", "--render", "out.png"], out _, out _), "Window allowed render.");
});
Test("Windows logon selects silent tray mode and rejects ambiguous flags", () =>
{
    Check(DailyOptions.TryParse(["--autostart", "--codex-home", root], out var startup, out _)
        && startup is { AutoStart: true, ShowOnStartup: false, Standalone: false, Demo: false } && startup.Home == root,
        "Windows logon must start a hidden tray.");
    foreach (var action in new[] { "on", "off", "status" })
        Check(DailyOptions.TryParse(["--startup", action], out var parsed, out _) && parsed?.StartupAction == action,
            "Missing startup action " + action);
    foreach (string[] invalid in new string[][] {
        ["--autostart", "--show"], ["--window", "--autostart"], ["--autostart", "--demo"],
        ["--autostart", "--snapshot", "a.json"], ["--startup", "off", "--autostart"],
        ["--show", "--startup", "on"], ["--startup", "on", "--render", "aa.png"],
        ["--startup", "off", "--demo"], ["--startup"], ["--startup", "toggle"],
        ["--startup", "on", "--startup", "off"] })
        Check(!DailyOptions.TryParse(invalid, out _, out _), "Accepted ambiguous logon request");
    Check(DailyOptions.HelpText.Contains("--autostart") && DailyOptions.HelpText.Contains("--startup"),
        "Missing help for startup settings.");
});
Test("show rejects non-interactive exports and keeps help informational", () =>
{
    Check(!DailyOptions.TryParse(["--show", "--snapshot", "usage.json"], out _, out _), "Show allowed a snapshot.");
    Check(!DailyOptions.TryParse(["--render", "usage.png", "--show"], out _, out _), "Show allowed a render.");
    Check(DailyOptions.TryParse(["--show", "--help", "--codex-home", "a\0b"], out var help, out _) && help!.ShowHelp,
        "Help with show should skip data path resolution.");
});
Test("invalid CLI is bounded and never throws", () =>
{
    foreach (var input in new[] { new[] { "--bad" }, new[] { "--snapshot" }, new[] { "--snapshot", "--demo" }, new[] { "--codex-home", "a\0b" }, new[] { "--codex-home", " " }, new[] { "--codex-home", new string('x', 40000) } })
    {
        Check(!DailyOptions.TryParse(input, out _, out var error), "Invalid arguments accepted.");
        Check(error is { Length: > 0 and <= 256 }, "Unbounded/missing error.");
    }
});
Test("render snapshot conflict and missing settings path reject", () =>
{
    Check(!DailyOptions.TryParse(["--render", "r.png", "--snapshot", "s.json"], out _, out _), "Incompatible modes accepted.");
    Check(!DailyOptions.TryParse(["--settings-dir"], out _, out _), "Missing settings value accepted.");
});
Test("help and version do not resolve invalid paths or access stores", () =>
{
    Check(DailyOptions.TryParse(["--help", "--codex-home", "a\0b"], out var help, out _) && help!.ShowHelp, "Help resolved a data path.");
    Check(DailyOptions.TryParse(["--version"], out var version, out _) && version!.ShowVersion, "Version rejected.");
});
Test("path errors reject devices and alternate data streams", () =>
{
    Check(!DailyOptions.TryParse(["--snapshot", Path.Combine(root, "NUL")], out _, out _), "Device accepted.");
    Check(!DailyOptions.TryParse(["--snapshot", Path.Combine(root, "file:stream")], out _, out _), "ADS accepted.");
});
Test("analysis can reuse the tray without activating it on Windows login", () =>
{
    Check(DailyOptions.TryParse(["--analysis"],out var opts,out _) && opts is { ShowAnalysis: true, AutoStart: false },
        "Missing analysis launch");
    foreach (var option in new[] { "--show", "--window", "--autostart", "--snapshot", "--render", "--startup" })
        Check(!DailyOptions.TryParse(["--analysis",option,..(option is "--render" or "--snapshot" ? new[]{"sample"} :
            option == "--startup" ? new[]{"status"} : Array.Empty<string>())],out _,out _), "Conflicting launch accepted");
    var home=Path.Combine(root,"analysis-pipe");
    using var primary=SingleInstanceCoordinator.Acquire(home);
    int shows=0, analyses=0;
    primary.StartListening(()=>Interlocked.Increment(ref shows),()=>Interlocked.Increment(ref analyses));
    using var client=SingleInstanceCoordinator.Acquire(home);
    Check(client.TryActivateFromLaunchAsync(TimeSpan.FromSeconds(2),true).GetAwaiter().GetResult()
        && Volatile.Read(ref shows)==0 && Volatile.Read(ref analyses)==1,"Wrong activation target");
});
Test("same normalized home owns one local instance and bounded activation", () =>
{
    var home = Path.Combine(root, "instance");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    Check(primary.IsPrimary, "First instance was not primary.");
    var calls = 0;
    primary.StartListening(() => Interlocked.Increment(ref calls));
    using var secondary = SingleInstanceCoordinator.Acquire(Path.Combine(home, ".") + Path.DirectorySeparatorChar);
    Check(!secondary.IsPrimary, "Normalized home created another primary.");
    Check(secondary.TryActivateAsync(TimeSpan.FromSeconds(2), _ =>
        throw new InvalidOperationException("In-process endpoint was offered foreground permission.")).GetAwaiter().GetResult(),
        "Activation not acknowledged.");
    Check(Volatile.Read(ref calls) == 1, "Activation callback count wrong.");
    using var distinct = SingleInstanceCoordinator.Acquire(Path.Combine(root, "other-home"));
    Check(distinct.IsPrimary, "Distinct home collided.");
});
Test("isolated pipe exposes protected exact-user ACL with explicit network denial", () =>
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    using var identity = WindowsIdentity.GetCurrent();
    var user = identity.User!;
    var home = Path.Combine(root, "acl-readback");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    Check(primary.IsPrimary, "ACL fixture did not own the endpoint.");
    using var client = new NamedPipeClientStream(".", Endpoint(home), PipeDirection.InOut, PipeOptions.Asynchronous);
    client.Connect(2000);
    var actual = client.GetAccessControl();
    var rules = actual.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
    var network = new SecurityIdentifier(WellKnownSidType.NetworkSid, null);
    var networkDenied = false;
    var userAllowed = false;
    foreach (var rule in rules)
    {
        Check(!rule.IsInherited, "Real pipe contains an inherited ACE.");
        if (rule.IdentityReference.Equals(network) && rule.AccessControlType == AccessControlType.Deny && rule.PipeAccessRights == PipeAccessRights.FullControl) networkDenied = true;
        if (rule.IdentityReference.Equals(user) && rule.AccessControlType == AccessControlType.Allow && rule.PipeAccessRights == (PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize)) userAllowed = true;
    }
    Check(networkDenied, "Missing explicit NETWORK denial on the real pipe.");
    Check(user.Equals(actual.GetOwner(typeof(SecurityIdentifier))), "Real pipe owner differs from the current User SID.");
    Check(actual.AreAccessRulesProtected, "Real pipe ACL allows inheritance.");
    Check(rules.Length == 2, "Unexpected pipe ACEs.");
    Check(userAllowed, "Real pipe grants unexpected user or permissions.");
    Console.WriteLine("ACL-READBACK owner=user; protected=true; NETWORK=deny-full; user=read-write/create-instance/synchronize; inherited=false");
});
Test("synthetic unequal User and token Owner SIDs retain exact-user ownership and match branches", () =>
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    // Constructed identifiers only: this is not a cross-user or token impersonation test.
    var user = new SecurityIdentifier("S-1-5-21-111111111-222222222-333333333-1001");
    var tokenOwner = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
    Check(!user.Equals(tokenOwner), "Synthetic User and Owner must differ.");
    var security = SingleInstanceCoordinator.CreatePipeSecurity(user);
    Check(user.Equals(security.GetOwner(typeof(SecurityIdentifier))) && !tokenOwner.Equals(security.GetOwner(typeof(SecurityIdentifier))), "ACL selected token Owner instead of User.");
    Check(SingleInstanceCoordinator.IsOwnedByUser(security, user), "Matching User owner rejected.");
    Check(!SingleInstanceCoordinator.IsOwnedByUser(security, tokenOwner), "Different User owner accepted.");
    security.SetOwner(tokenOwner);
    Check(!SingleInstanceCoordinator.IsOwnedByUser(security, user), "Token Owner was accepted for a different User.");
    Console.WriteLine("SYNTHETIC-SIDS User!=token-Owner; match=accepted; mismatch=rejected; no cross-user execution");
});
Test("primary exit releases ownership for next launch", () =>
{
    var home = Path.Combine(root, "reopen");
    using (var first = SingleInstanceCoordinator.Acquire(home)) Check(first.IsPrimary, "First primary failed.");
    using var second = SingleInstanceCoordinator.Acquire(home);
    Check(second.IsPrimary, "Disposed primary left ownership behind.");
});
Test("separate process activates the existing primary without duplicate ownership", () =>
{
    var home = Path.Combine(root, "cross-process");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    Check(primary.IsPrimary, "Primary acquisition failed.");
    var calls = 0;
    primary.StartListening(() => Interlocked.Increment(ref calls));
    var start = new ProcessStartInfo(apphostAlias ?? Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    var genericHost = string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase);
    if (genericHost)
        start.ArgumentList.Add(typeof(PanelSettings).Assembly.Location);
    start.ArgumentList.Add("--activation-worker"); start.ArgumentList.Add(home.ToLowerInvariant());
    using var firstWorker = Process.Start(start)!;
    using var secondWorker = Process.Start(start)!;
    try
    {
        Check(firstWorker.WaitForExit(5000) && secondWorker.WaitForExit(5000), "Secondary processes did not return within bounded activation interval.");
        var firstOutput = firstWorker.StandardOutput.ReadToEnd().Trim();
        var secondOutput = secondWorker.StandardOutput.ReadToEnd().Trim();
        var diagnostics = $"exit={firstWorker.ExitCode},{secondWorker.ExitCode}; calls={Volatile.Read(ref calls)}; stdout={firstOutput}/{secondOutput}; stderr={firstWorker.StandardError.ReadToEnd()}{secondWorker.StandardError.ReadToEnd()}";
        Check(firstWorker.ExitCode == 0 && secondWorker.ExitCode == 0 && Volatile.Read(ref calls) == 2, "Separate processes failed activation: " + diagnostics);
        var foregroundTarget = genericHost ? "" : $"FOREGROUND-TARGET {Environment.ProcessId}";
        Check(firstOutput == foregroundTarget && secondOutput == foregroundTarget, "Secondary did not offer foreground permission to the connected primary: " + diagnostics);
        Console.WriteLine(genericHost
            ? "ACTIVATION-WORKERS exits=0,0; calls=2; foreground grant skipped for generic host"
            : "ACTIVATION-WORKERS exits=0,0; calls=2; foreground grant offered twice to the primary and denied by test double");
    }
    finally
    {
        foreach (var worker in new[] { firstWorker, secondWorker })
            if (!worker.HasExited) { worker.Kill(); Check(worker.WaitForExit(3000), "Synthetic worker did not exit after termination."); }
    }
});
Test("different image receives the existing show request without foreground permission", () =>
{
    var home = Path.Combine(root, "different-image");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    Check(primary.IsPrimary, "Primary acquisition failed.");
    var calls = 0;
    primary.StartListening(() => Interlocked.Increment(ref calls));

    var different = Directory.CreateDirectory(Path.Combine(root, "different-image-worker")).FullName;
    var image = Path.ChangeExtension(typeof(PanelSettings).Assembly.Location, ".exe");
    var stem = Path.GetFileNameWithoutExtension(image);
    foreach (var extension in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
        File.Copy(Path.Combine(AppContext.BaseDirectory, stem + extension), Path.Combine(different, stem + extension));
    var start = new ProcessStartInfo(Path.Combine(different, Path.GetFileName(image)))
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
    };
    start.ArgumentList.Add("--activation-worker");
    start.ArgumentList.Add(home);
    using var worker = Process.Start(start)!;
    try
    {
        Check(worker.WaitForExit(5000), "Different-image secondary timed out.");
        Check(worker.ExitCode == 0 && Volatile.Read(ref calls) == 1, "Different image did not deliver the show request.");
        Check(worker.StandardOutput.ReadToEnd().Trim().Length == 0, "The worker offered foreground permission to a different image.");
    }
    finally
    {
        if (!worker.HasExited) { worker.Kill(); Check(worker.WaitForExit(3000), "Synthetic worker did not exit after termination."); }
    }
});
Test("nonlistening primary activation timeout is bounded", () =>
{
    var home = Path.Combine(root, "timeout");
    using var first = SingleInstanceCoordinator.Acquire(home);
    using var second = SingleInstanceCoordinator.Acquire(home);
    var timer = Stopwatch.StartNew();
    Check(!second.TryActivateAsync(TimeSpan.FromMilliseconds(200)).GetAwaiter().GetResult(), "Unserved activation acknowledged.");
    Check(timer.Elapsed < TimeSpan.FromSeconds(2), "Activation hung.");
});
Test("absent acknowledgement times out and releases the client connection", () => CheckClientReleases("no-ack"));
Test("partial acknowledgement times out and releases the client connection", () => CheckClientReleases("partial-ack", "o"u8.ToArray()));
Test("incorrect acknowledgement fails and releases the client connection", () => CheckClientReleases("incorrect-ack", "no\n"u8.ToArray()));
Test("cancellation after connection releases the client connection", () => CheckClientReleases("cancelled-ack", cancelAfterRequest: true));
Test("activation timeout limits and pre-cancelled requests fail promptly", () =>
{
    var home = Path.Combine(root, "invalid-timeout");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    using var secondary = SingleInstanceCoordinator.Acquire(home);
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    var timer = Stopwatch.StartNew();
    foreach (var timeout in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1), TimeSpan.FromSeconds(5) + TimeSpan.FromTicks(1) })
        Check(!secondary.TryActivateAsync(timeout).GetAwaiter().GetResult(), "Invalid timeout was accepted.");
    Check(!secondary.TryActivateAsync(TimeSpan.FromSeconds(5), cancellation.Token).GetAwaiter().GetResult(), "Pre-cancelled activation succeeded.");
    Check(timer.Elapsed < TimeSpan.FromSeconds(1), "Invalid or cancelled activation did not fail promptly.");
});
Test("missing receipt releases the server slot within its request deadline", () =>
{
    var home = Path.Combine(root, "missing-receipt");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    var calls = 0;
    primary.StartListening(() => Interlocked.Increment(ref calls));
    using (var client = new NamedPipeClientStream(".", Endpoint(home), PipeDirection.InOut, PipeOptions.Asynchronous))
    {
        client.Connect(2000);
        client.Write("activate\n"u8);
        client.Flush();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var acknowledgement = new byte[3];
        client.ReadExactlyAsync(acknowledgement, budget.Token).AsTask().GetAwaiter().GetResult();
        Check(acknowledgement.AsSpan().SequenceEqual("ok\n"u8), "Fixture did not receive the fixed acknowledgement.");
        var timer = Stopwatch.StartNew();
        Check(client.ReadAsync(new byte[1], budget.Token).AsTask().GetAwaiter().GetResult() == 0, "Server did not close a client withholding its receipt.");
        Check(timer.Elapsed < TimeSpan.FromSeconds(2), "Missing receipt retained the server slot.");
    }
    using var secondary = SingleInstanceCoordinator.Acquire(home);
    Check(!secondary.IsPrimary && secondary.TryActivateAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(), "Missing receipt prevented the next valid activation.");
    Check(Volatile.Read(ref calls) == 2, "Callback count changed after missing receipt recovery.");
});
Test("dispose cancels an incomplete request and releases endpoint ownership promptly", () =>
{
    var home = Path.Combine(root, "dispose-incomplete");
    using var primary = SingleInstanceCoordinator.Acquire(home);
    primary.StartListening(() => throw new InvalidOperationException("Incomplete request activated."));
    using var client = new NamedPipeClientStream(".", Endpoint(home), PipeDirection.InOut, PipeOptions.Asynchronous);
    client.Connect(2000);
    client.WriteByte((byte)'a');
    client.Flush();
    var timer = Stopwatch.StartNew();
    primary.Dispose();
    Check(timer.Elapsed < TimeSpan.FromSeconds(2), "Dispose exceeded its cancellation bound.");
    client.Dispose();
    using var replacement = SingleInstanceCoordinator.Acquire(home);
    Check(replacement.IsPrimary, "Dispose retained the endpoint after an incomplete request.");
});
Test("malformed and incomplete local requests do not activate and do not block later valid requests", () =>
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    var home = Path.Combine(root, "malformed");
    var endpoint = Endpoint(home);
    using var primary = SingleInstanceCoordinator.Acquire(home);
    var calls = 0;
    primary.StartListening(() => Interlocked.Increment(ref calls));
    using (var malformed = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous))
    {
        malformed.Connect(2000);
        malformed.Write("shutdown\n"u8);
        malformed.Flush();
    }
    using (var incomplete = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous))
    {
        incomplete.Connect(2000);
        incomplete.WriteByte((byte)'a'); incomplete.Flush();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = incomplete.ReadAsync(new byte[1], timeout.Token).AsTask().GetAwaiter().GetResult();
        Check(result == 0, "Incomplete peer was not disconnected.");
    }
    Check(Volatile.Read(ref calls) == 0, "Malformed command activated the app.");
    using var secondary = SingleInstanceCoordinator.Acquire(home);
    Check(secondary.TryActivateAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult() && Volatile.Read(ref calls) == 1, "Malformed client blocked legitimate activation.");
});
Console.WriteLine($"RESULT {passed} passed; {failed} failed");
return failed == 0 ? 0 : 1;
