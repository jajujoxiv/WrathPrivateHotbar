using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.UI;
using WrathCombo.Core;
using WrathCombo.Services;
using WrathPrivateHotbar;

internal static class RotationCases
{
    private const int Key = 0x41;
    private const string Option = "WrathComboの自動実行を一時停止";
    private const string Diagnostics = "トラブル時の診断";

    private static void Configure(Simulation game, bool reaction = true)
    {
        game.JobId = 30;
        game.ReAction.IsLoaded = reaction;
        TestWrath.Root = TestWrath.NativeRoot = 2240;
        TestWrath.Next = 2259;
        game.Bind(8, 3, Key);
        game.Place(8, 3, 2240);
        game.Place(3, 0, 2240);
        game.Place(2, 10, 25778);
        File.WriteAllText(Path.Combine(game.GetPluginConfigDirectory(), "preferences-2.0.0.json"),
            """{"Schema":3,"Bar":8,"Turbo":true,"RepeatOutOfCombat":true,"RepeatMs":80}""");
        DesktopInput.DesktopKeys = [];
    }

    internal static void Replay(Func<Simulation, Plugin> load, Action<bool,string> check, bool external)
    {
        using var clock = new SimulationClock();
        using var game = new Simulation();
        using var provider = new ActionReplacer();
        Service.ActionReplacer = provider;
        Configure(game, external);
        game.Rotation.Saved = true;
        int afterRelease;
        using (var plugin = load(game))
        {
            game.Tick();
            DesktopInput.DesktopKeys!.Add(Key);
            game.PressPointer(8, 3);
            game.Tick();
            foreach (uint next in new uint[] { 18806, 2267, 25778 })
            {
                TestWrath.Next = next;
                clock.Advance(600);
                // Model contention at a ready window. If a direct request wins,
                // the subsequent held-slot request cannot use the same window.
                int accepted = game.Accepted.Count;
                game.Rotation.RunAutoAction(game);
                game.RejectNext = game.Accepted.Count != accepted;
                if (external) game.PressPointer(8, 3);
                game.Tick();
                game.RejectNext = false;
            }
            int before = game.Accepted.Count;
            int sounds = UIGlobals.Sounds;
            int flashes = AddonActionBarBase.Pulses.Count;
            DesktopInput.DesktopKeys.Clear();
            game.Tick();
            for (int i = 0; i < 4; i++)
            {
                clock.Advance(2500);
                game.Rotation.RunAutoAction(game);
                game.Tick();
            }
            afterRelease = game.Accepted.Count - before;
            Console.WriteLine($"Hold ({(external ? "external slot repeats" : "built-in")}), accepted IDs: {string.Join(",", game.Accepted)}. After release: {afterRelease}");
            check(game.Accepted.SequenceEqual(new uint[] { 2259, 18806, 2267, 25778 }) &&
                game.Dispatches == 4 && afterRelease == 0, "extra opener or missing selected action");
            check(sounds == UIGlobals.Sounds && flashes == AddonActionBarBase.Pulses.Count,
                "release created a flash or a sound");
            check(!game.Rotation.Enabled && game.Rotation.Saved && game.Rotation.Writes == 1 &&
                game.Rotation.Registered == 1, "auto-rotation was not paused exactly once");
            game.PressPointer(3, 0);
            check(game.LastUsed == 2240, "guard altered an ordinary bar");
        }
        check(game.Rotation.Released == 1 && game.Rotation.Enabled && provider.ActionReplacingEnabled,
            "unload failed to return control to Wrath");
    }

    internal static void Run(Func<Simulation, Plugin> load, Action<bool, string> check)
    {
        Replay(load, check, true);
        Replay(load, check, false);
        CheckLifecycle(load, check);
        CheckRefusals(load, check);
        CheckPending(load, check);
        CheckEvidence(load, check);
        CheckLateRelease(load, check);
    }

    private static void CheckLifecycle(Func<Simulation, Plugin> load, Action<bool,string> check)
    {
        using var clock = new SimulationClock();
        using var game = new Simulation();
        using var provider = new ActionReplacer();
        Service.ActionReplacer = provider;
        Configure(game);
        var rotation = game.Rotation;
        using var plugin = load(game);
        game.Tick();
        check(rotation.Registered == 0 && !rotation.Enabled, "already-off auto-rotation was locked");
        rotation.Ready = false;
        rotation.Saved = true;
        clock.Advance(800); game.Tick();
        check(rotation.Registered == 0, "registered before IPC was ready");
        rotation.Ready = true;
        clock.Advance(800); game.Tick();
        check(!rotation.Enabled && rotation.Registered == 1, "late activation went unhandled");
        game.Command("config");
        ImGui.OpenHeader = "配置・連打";
        ImGui.ToggleLabel = Option;
        game.RenderGui(); game.Tick();
        check(rotation.Enabled && rotation.Released == 1, "user opt-out didn't release auto-rotation");
        clock.Advance(1000); game.Tick();
        check(rotation.Registered == 1, "opt-out was ignored");
        ImGui.ToggleLabel = Option;
        game.RenderGui(); game.Tick();
        ImGui.OpenHeader = null;
        check(rotation.Registered == 2 && !rotation.Enabled, "opt-in did not reacquire control");
        game.JobId = 35; clock.Advance(1200); game.Tick();
        check(!rotation.Enabled && rotation.Registered == 2, "job change dropped the guard");
        rotation.Saved = false;
        game.IsLoggedIn = false; game.Tick();
        check(rotation.Released == 2 && !rotation.Enabled, "logout overrode a new user setting");
        game.IsLoggedIn = true; rotation.Saved = true; game.Tick();
        check(!rotation.Enabled && rotation.Registered == 3, "login did not establish a new session");
        game.Wrath.IsLoaded = false; game.Notify(); game.Tick();
        check(rotation.Released == 3 && rotation.Enabled, "disconnect retained a lease");
        game.Wrath.IsLoaded = true; game.Notify(); game.Tick();
        check(!rotation.Enabled && rotation.Registered == 4, "reloaded provider not protected");
        rotation.Override = true;
        clock.Advance(800); game.Tick(); clock.Advance(800); game.Tick();
        check(rotation.Enabled && rotation.Writes == 4 && rotation.Registered == 4,
            "re-asserted control after manual revocation or a competing lease");
    }

    private static void CheckRefusals(Func<Simulation, Plugin> load, Action<bool,string> check)
    {
        foreach (string problem in new[] { "denied", "failed write", "no effect", "missing IPC", "setter unavailable", "timed out" })
        {
            using var clock = new SimulationClock();
            using var game = new Simulation();
            using var provider = new ActionReplacer();
            Service.ActionReplacer = provider;
            Configure(game);
            var rotation = game.Rotation;
            rotation.Saved = true;
            rotation.Refuse = problem == "denied";
            rotation.IgnoreWrite = problem == "no effect";
            rotation.FailQuery = problem == "missing IPC";
            rotation.FailWrite = problem == "setter unavailable";
            if (problem == "failed write") rotation.SetResult = 10;
            if (problem == "timed out") rotation.SetResult = 1;
            using var plugin = load(game);
            game.Tick(); game.Command("config");
            clock.Advance(4500); game.Tick(); game.RenderGui();
            check(rotation.Registered <= 1 && rotation.Lease == null && rotation.Enabled &&
                ImGui.Messages.Any(x => x.Contains("/wrath auto off")) &&
                !ImGui.Messages.Any(x => x.Contains("自動実行を一時停止中")), "invalid status or leaked control: " + problem);
            game.PressSlot(8, 3);
            check(game.LastUsed == 2259, "IPC failure blocked selection: " + problem);
            game.PressSlot(3, 0);
            check(game.LastUsed == 2240, "IPC failure broke isolation: " + problem);
        }
    }

    private static void CheckPending(Func<Simulation, Plugin> load, Action<bool,string> check)
    {
        using var clock = new SimulationClock();
        using var game = new Simulation();
        using var provider = new ActionReplacer();
        Service.ActionReplacer = provider;
        Configure(game);
        var rotation = game.Rotation;
        rotation.Saved = true;
        rotation.SetResult = 1;
        using var plugin = load(game);
        game.Tick(); game.Command("config"); game.RenderGui();
        check(rotation.Enabled && rotation.Lease != null && ImGui.Messages.Any(x => x.Contains("まだON")),
            "reported success before asynchronous completion");
        rotation.Override = false; clock.Advance(300); game.Tick(); game.RenderGui();
        check(rotation.Writes == 1 && ImGui.Messages.Any(x => x.Contains("自動実行を一時停止中")),
            "did not verify actual completion");
        rotation.FailRelease = true;
        ImGui.OpenHeader = "配置・連打";
        ImGui.ToggleLabel = Option;
        game.RenderGui(); game.Tick(); game.RenderGui();
        check(!rotation.Enabled && !ImGui.Messages.Any(x => x.Contains("自動実行を一時停止中")),
            "reported active lease after opt-out failed");
        rotation.FailRelease = false; clock.Advance(4000); game.Tick();
        check(rotation.Enabled && rotation.Released == 1 && rotation.Writes == 1, "lost control token during failed release");
        ImGui.OpenHeader = null;
    }

    private static void CheckEvidence(Func<Simulation, Plugin> load, Action<bool,string> check)
    {
        using var clock = new SimulationClock();
        using var game = new Simulation();
        using var provider = new ActionReplacer();
        Service.ActionReplacer = provider;
        Configure(game);
        using var plugin = load(game);
        game.Tick(); game.Command("config");
        ImGui.OpenHeader = Diagnostics;
        string Receipt()
        {
            game.Tick(); game.RenderGui();
            return ImGui.Messages.Single(x => x.StartsWith("直近のクライアント実行"));
        }
        DesktopInput.DesktopKeys!.Add(Key);
        game.Tick(); game.DirectUse(2259);
        check(Receipt().Contains("実行枠不明 → 2259"), "held-key inference was presented as a slot receipt");
        game.QueueNext = true;
        game.PressSlot(8, 3); game.Tick();
        DesktopInput.DesktopKeys.Clear(); game.Tick();
        game.FireQueued();
        string queued = Receipt();
        check(queued.Contains("HB8-4 → 2259") && queued.Contains("先行入力"), "queue lost its origin on release");
        game.DirectUse(2240); game.DirectUse(2240);
        check(Receipt().Contains("実行枠不明 → 2240（連続 2回）"), "repeated unattributed opener not identifiable");
        game.PressSlot(3, 0);
        check(Receipt().Contains("HB3-1 → 2240"), "ordinary input lost its source");
        game.DirectUse(2240);
        check(Receipt().Contains("連続 1回"), "ordinary input did not end the unattributed run");
        ImGui.OpenHeader = null;
    }

    private static void CheckLateRelease(Func<Simulation, Plugin> load, Action<bool,string> check)
    {
        using var clock = new SimulationClock();
        using var game = new Simulation();
        using var provider = new ActionReplacer();
        Service.ActionReplacer = provider;
        Configure(game, false);
        using var plugin = load(game);
        game.Tick();
        DesktopInput.DesktopKeys!.Add(Key);
        game.PressSlot(8, 3); game.Tick();
        int reads = 0;
        DesktopInput.ReadOverride = key => key == Key && ++reads == 1;
        clock.Advance(90); game.Tick();
        DesktopInput.ReadOverride = null;
        clock.Advance(90); game.Tick();
        check(reads >= 2 && game.Dispatches == 1, "released after sampling but before repeat dispatch");
        DesktopInput.DesktopKeys.Clear(); game.Tick();
        DesktopInput.DesktopKeys.Add(Key); game.PressSlot(8, 3); game.Tick();
        clock.Advance(90); game.Tick();
        check(game.Dispatches == 3, "a new press did not rearm built-in repeat");
    }
}
