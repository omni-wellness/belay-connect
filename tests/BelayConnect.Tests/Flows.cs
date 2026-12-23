using Xunit;
using System.Text;
using BelayConnect.Core;
using BelayConnect.Protocol;
using BelayConnect.Synthetic;

namespace BelayConnect.Tests;

/// <summary>What a run, a person and an attacker each get, through the whole endpoint.</summary>
public sealed class Flows
{
    private static async Task<World> StartAsync(Action<World>? set = null, bool lease = true)
    {
        var world = new World();
        set?.Invoke(world);
        await world.InitializeAsync();
        Assert.Equal(AgentStates.On, world.Agent.State);
        if (lease) Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire)));
        return world;
    }

    [Fact]
    public async Task A_note_is_written_for_the_right_patient_read_back_and_recorded_without_PHI()
    {
        var world = await StartAsync();
        var windows = await world.SendAsync(world.Command(2, new DesktopCommand(Kinds.Windows)));
        // The mail window is open beside it and is not there.
        Assert.Equal(["root-form"], windows.Windows!.Select(window => window.WindowId));

        Assert.Equal("verified:ok", await world.ActAsync(3, World.Write()));
        Assert.Equal("First entry", world.Form.Note);
        // Writing the same again would prove nothing, so it is not done.
        Assert.Equal("refused:already_so", await world.ActAsync(4, World.Write()));
        Assert.Equal(1, world.Form.Acts);

        await world.Agent.SyncAsync(default);
        var file = await File.ReadAllTextAsync(world.Receipts);
        var said = file + string.Concat(file.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
            Encoding.UTF8.GetString(Wire.UnB64(Wire.Decode<SignedEnvelope>(Encoding.UTF8.GetBytes(line)).Payload))));
        Assert.All(World.Private, value => Assert.DoesNotContain(value, said, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Enumerable.Range(1, world.Kept.Count).Select(seq => (long)seq), world.Kept.Select(receipt => receipt.Seq));
        Assert.Contains(world.Kept, receipt => receipt is { Event: "act", Code: "verified:ok", IdentifiersMatched: 2 });
        await world.DisposeAsync();
    }

    [Fact]
    public async Task Nothing_reaches_the_chart_when_the_patient_or_the_control_is_in_doubt()
    {
        var world = await StartAsync();
        var seq = 10L;
        async Task Refused(string code, ActTerms act) => Assert.Equal("refused:" + code, await world.ActAsync(seq++, act));

        await Refused("patient_mismatch", World.Write(patient: World.Patient with { Identifiers = [new("name", "Testa Synthetics"), new("dob", "1960-01-02")] }));
        await Refused("patient_identifiers_too_few", World.Write(patient: World.Patient with { Identifiers = [new("name", "Testa Synthetic"), new("name", "Testa Synthetic")] }));
        await Refused("patient_not_leased", World.Write(patient: World.Patient with { PatientRef = "patient-2" }));
        await Refused("patient_required", World.Write() with { Patient = null });
        await Refused("sign_in_is_yours", World.Write() with { Control = new ControlLocator("edit", "Password") });
        await Refused("app_not_allowed", World.Write() with { WindowId = "root-mail" });
        await Refused("control_missing", World.Write() with { Control = new ControlLocator("edit", "Notes") });
        world.Form.Duplicate = true;
        await Refused("control_ambiguous", World.Write());
        world.Form.Duplicate = false;
        world.Form.Truncated = true;
        await Refused("window_too_large", World.Write());
        Assert.Equal(0, world.Form.Acts);
        Assert.False(world.Agent.Desk.Uncertain);

        // A step that follows at once spends one reading less, and still sees that the chart or a person has changed.
        (world.Form.Truncated, var walks) = (false, new List<int>());
        async Task<string> Counted(string text)
        {
            var from = world.Noca.Walks;
            var code = await world.ActAsync(seq++, World.Write(text));
            walks.Add(world.Noca.Walks - from);
            return code;
        }
        Assert.Equal(["verified:ok", "verified:ok"], [await Counted("First entry"), await Counted("First entry. And more.")]);
        Assert.Equal(1, walks[0] - walks[1]);
        world.Form.PersonName = "Rosa Synthetic";
        Assert.Equal("refused:patient_mismatch", await Counted("Again"));
        Assert.Equal("First entry. And more.", world.Form.Note);
        await world.DisposeAsync();
    }

    [Fact]
    public async Task The_chart_is_checked_by_the_clinics_own_list_in_its_order()
    {
        var everything = new PatientCheck("patient-1", [new("name", "Testa Synthetic"), new("dob", "1960-01-02"),
            new("first_name", "Testa"), new("last_name", "Synthetic")]);
        IdentityCheck dob = new("dob", "dob", World.Dob), name = new("name", "name", World.Named);
        // The first initial against the name on the screen, and only once the birth date is right.
        IdentityCheck initial = new("initial", "first_name", World.Named, "initial", "matched", "dob");
        // The name where it is shown; otherwise the birth date.
        IdentityCheck otherwise = new("else", "dob", World.Dob, "whole", "not_shown", "name");
        const string ok = "verified:ok", wrong = "refused:patient_mismatch", invalid = "refused:patient_checks_invalid";
        var cases = new (IdentityCheck[] Checks, Action<PlainForm> Screen, string Code)[]
        {
            ([dob], _ => { }, ok),
            ([dob], form => form.Dob = "02/01/1960", wrong),
            ([dob, initial], form => form.PersonName = "T. Synthetic", ok),
            ([dob, initial], form => form.PersonName = "Rosa Synthetic", wrong),
            ([dob, initial], form => form.Dob = "02/01/1960", wrong),
            ([name, otherwise], form => form.Dob = "somewhere else", ok),
            ([name, otherwise], form => form.PersonName = "", ok),
            ([name, otherwise], form => (form.PersonName, form.Dob) = ("", "02/01/1960"), wrong),
            // Shown and wrong is never made good by something else.
            ([name, otherwise], form => form.PersonName = "Rosa Synthetic", wrong),
            ([name], form => form.PersonName = "", wrong),
            ([new("name", "last_name", World.Named, "contains")], _ => { }, ok),
            ([new("name", "last_name", World.Named, "contains")], form => form.PersonName = "Testa Synthetics", wrong),
            ([dob with { Match = "contains" }], form => form.Dob = "Born 1/2/1960 (66 years)", ok),
            ([dob with { Match = "contains" }], form => form.Dob = "Born 1/12/1960 (66 years)", wrong),
            // A list that cannot mean anything allows nothing.
            ([], _ => { }, "refused:patient_identifiers_too_few"),
            ([initial, dob], _ => { }, invalid),
            ([dob, dob], _ => { }, invalid),
            ([dob with { Match = "initial" }], _ => { }, invalid),
            ([dob with { Match = "sounds_like" }], _ => { }, invalid),
            ([new("x", "phone", World.Named)], _ => { }, "refused:patient_identifiers_too_few"),
        };
        var world = await StartAsync();
        var seq = 10L;
        foreach (var (checks, screen, code) in cases)
        {
            (world.Form.PersonName, world.Form.Dob, world.Checks) = ("Testa Synthetic", "01/02/1960", checks);
            screen(world.Form);
            await world.Agent.SyncAsync(default);
            var said = await world.ActAsync(seq, World.Write($"Comment {seq}", everything));
            Assert.True(said == code, $"case {seq - 10}: {said}, not {code}");
            seq++;
        }
        await world.DisposeAsync();
    }

    [Fact]
    public async Task A_long_window_is_judged_whole_and_read_only_as_far_as_asked_and_for_this_patient()
    {
        // Regression, NOCA 0.0.1 measured 2026-12-21: its outline ends at 200 nodes without saying so.
        var world = await StartAsync(set => set.Form.Rows = 450);
        DesktopCommand Read(string? find) => new(Kinds.Window, Observe: new ObserveTerms("form", "root-form", 500, find, World.Patient));
        var found = (await world.SendAsync(world.Command(2, Read("Result 449")))).Nodes!;
        Assert.Equal("Result 449 44.9 kg", found[^1].Name);
        Assert.DoesNotContain(found, node => node.Name == "Result 7 0.7 kg");

        world.Form.Duplicate = true;
        var twice = await world.SendAsync(world.Command(3, new DesktopCommand(Kinds.Act, Act: World.Write())));
        Assert.Equal("control_ambiguous", twice.Code);
        Assert.Equal(2, twice.Nodes!.Count(node => node.Name == "Comment"));
        world.Form.Duplicate = false;

        var wrote = await world.SendAsync(world.Command(4, new DesktopCommand(Kinds.Act, Act: World.Write())));
        Assert.Equal("verified", wrote.Outcome);
        // Only what is new: the note, inside its window.
        Assert.Equal(["Plain Form", "Comment"], wrote.Nodes!.Select(node => node.Name));

        world.Form.PersonName = "Rosa Synthetic";
        var other = await world.SendAsync(world.Command(5, Read(null)));
        Assert.Equal(("patient_mismatch", null), (other.Code, other.Nodes));
        await world.DisposeAsync();
    }

    [Fact]
    public async Task Another_clinic_another_endpoint_or_another_key_gets_nothing()
    {
        var one = await StartAsync();
        var two = await StartAsync();
        var act = new DesktopCommand(Kinds.Act, Act: World.Write());
        // Validly signed by Belay, for the other endpoint: replayed across tenants.
        await Forbidden(two, one.Command(2, act));
        await Forbidden(two, two.Command(2, act, organization: "8"));
        await Forbidden(two, two.Command(2, act, key: new SigningKey(Enumerable.Repeat((byte)9, 32).ToArray())));
        var changed = two.Command(2, act);
        await Forbidden(two, changed with { Payload = Wire.B64([.. Wire.UnB64(changed.Payload)[..^1], (byte)' ']) });
        // A signature Belay made for something else is not a command.
        await Forbidden(two, two.Belay.Sign(Domains.Approval, Wire.Decode<CommandBody>(Wire.UnB64(changed.Payload))));
        Assert.Equal(0, one.Form.Acts + two.Form.Acts);
        await one.DisposeAsync();
        await two.DisposeAsync();

        static async Task Forbidden(World world, SignedEnvelope envelope) =>
            Assert.Equal("http_403", (await Assert.ThrowsAsync<ProtocolException>(() => world.SendAsync(envelope))).Code);
    }

    [Fact]
    public async Task A_replayed_expired_or_competing_command_does_nothing()
    {
        var world = await StartAsync(lease: false);
        var acquire = world.Command(1, World.Acquire);
        Assert.Equal("ok:ok", await world.CodeAsync(acquire));
        var write = world.Command(5, new DesktopCommand(Kinds.Act, Act: World.Write()));
        Assert.Equal("verified:ok", await world.CodeAsync(write));
        world.Form.Note = "";
        Assert.Equal("refused:replayed", await world.CodeAsync(write));
        Assert.Equal("refused:replayed", await world.ActAsync(4, World.Write()));
        Assert.Equal("refused:expired", await world.CodeAsync(world.Command(6, World.Acquire, issued: World.Now - 60_000)));
        Assert.Equal("refused:lifetime_invalid", await world.CodeAsync(world.Command(6, World.Acquire, life: 3_600_000)));
        Assert.Equal("refused:lease_held", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-2")));
        Assert.Equal("refused:lease_unknown", await world.ActAsync(7, World.Write(), lease: "lease-2"));

        // The service restarts and has forgotten the lease; the recorded acquire must not bring it back.
        await world.RestartAsync();
        Assert.Equal("refused:replayed", await world.CodeAsync(acquire));
        Assert.Equal(1, world.Form.Acts);
        await world.DisposeAsync();
    }

    [Fact]
    public async Task A_destructive_step_needs_a_persons_approval_of_that_exact_action_once()
    {
        var world = await StartAsync();
        var sign = World.Press("Delete draft", "Deleted");
        Assert.Equal("refused:approval_required", await world.ActAsync(2, sign));
        Assert.Equal("refused:approval_mismatch", await world.ActAsync(3, sign, world.Approval(World.Write(), "a1")));
        Assert.Equal("refused:wrong_endpoint", await world.ActAsync(4, sign, world.Approval(sign, "a1", endpoint: "ep_other")));
        Assert.Equal("refused:approval_expired", await world.ActAsync(5, sign, world.Approval(sign, "a1", life: -1)));
        Assert.Equal("Draft", world.Form.Status);
        var approval = world.Approval(sign, "a1");
        Assert.Equal("verified:ok", await world.ActAsync(6, sign, approval));
        world.Form.Status = "Draft";
        Assert.Equal("refused:approval_used", await world.ActAsync(7, sign, approval));
        Assert.Equal(1, world.Form.Acts);
        await world.DisposeAsync();
    }

    [Fact]
    public async Task A_step_being_made_is_not_shown_as_one_to_check()
    {
        var world = await StartAsync();
        AgentStatus? during = null;
        world.Form.BeforeAct = () => during = world.Agent.Status();
        Assert.Equal("verified:ok", await world.ActAsync(2, World.Write()));
        // The mark is kept from before the step, for a computer that stops in the middle, but there is nothing to check yet.
        Assert.False(during!.CheckNeeded);
        Assert.True(world.Agent.Desk.Uncertain is false && world.Store.Read("uncertain") is null);
        world.Form.Swallows = true;
        await world.ActAsync(3, World.Write("again"));
        Assert.True(world.Agent.Status().CheckNeeded);
        await world.DisposeAsync();
    }

    [Theory]
    // Belay's autonomy modes (autonomy_mode.py): Manual, Auto no submit, Auto no Rx.
    [InlineData("Save", "Saved", "approval_required", "ok", "ok")]
    [InlineData("Submit form", "Submitted", "approval_required", "person_only", "ok")]
    [InlineData("Delete draft", "Deleted", "approval_required", "approval_required", "approval_required")]
    [InlineData("Send refill", "Refill sent", "person_only", "person_only", "person_only")]
    [InlineData("Sign form", "Signed", "person_only", "person_only", "person_only")]
    public async Task Each_mode_leaves_a_person_what_Belay_leaves_them_elsewhere(string button, string becomes, params string[] codes)
    {
        var world = await StartAsync();
        var seq = 2L;
        foreach (var (mode, code) in new[] { Modes.Manual, Modes.AutoNoSubmit, Modes.AutoNoRx }.Zip(codes))
        {
            world.Form.Status = "Draft";
            Assert.Equal(code == "ok" ? "verified:ok" : "refused:" + code, await world.ActAsync(seq++, World.Press(button, becomes, mode)));
            Assert.Equal(code == "ok" ? becomes : "Draft", world.Form.Status);
        }
        // No approval makes a person's own step Belay's, and a mode nobody knows is Manual.
        var act = World.Press(button, becomes, "auto_everything");
        world.Form.Status = "Draft";
        Assert.Equal(codes[2] == "person_only" ? "refused:person_only" : "refused:approval_required", await world.ActAsync(seq++, act));
        Assert.Equal(codes[2] == "person_only" ? "refused:person_only" : "verified:ok", await world.ActAsync(seq, act, world.Approval(act, "a1")));
        await world.DisposeAsync();
    }

    [Fact]
    public async Task A_person_watches_takes_over_does_the_step_and_gives_it_back()
    {
        var world = await StartAsync();
        var seq = 2L;
        Task<CommandResult> Send(string kind, SignedEnvelope? person, InputTerms? input = null) =>
            world.SendAsync(world.Command(seq++, new DesktopCommand(kind, Input: input), person: person));
        var click = new InputTerms("click", "frame-1", 0.5, 0.5);
        var dana = world.As("user:12");

        // Belay's signature alone is not a person: a model's command carries none, and one made for another place is no use here.
        Assert.Equal("person_required", (await Send(Kinds.ViewFrame, null)).Code);
        Assert.Equal("wrong_endpoint", (await Send(Kinds.ViewFrame, world.As("user:12", lease: "lease-9"))).Code);
        Assert.Equal("wrong_endpoint", (await Send(Kinds.PersonBegin, world.As("user:12", endpoint: "ep_other"))).Code);
        Assert.Equal("not_in_control", (await Send(Kinds.PersonInput, dana, click)).Code);

        Assert.Equal("belay", (await Send(Kinds.ViewFrame, dana)).Frame!.Holder);
        Assert.Equal("ok", (await Send(Kinds.PersonBegin, dana)).Code);
        Assert.Equal(("used_from_belay", "Dana Synthetic"), (world.Agent.Status().Hold, world.Agent.Status().Person));
        Assert.Equal("refused:person_in_control", await world.ActAsync(seq++, World.Write()));
        Assert.Equal("person_in_control", (await Send(Kinds.PersonBegin, world.As("user:13"))).Code);
        Assert.Equal("not_in_control", (await Send(Kinds.PersonInput, world.As("user:13"), click)).Code);
        Assert.Equal("sign_in_is_yours", (await Send(Kinds.PersonInput, dana, new InputTerms("text", "frame-1", Text: "secret"))).Code);
        Assert.Equal("ok", (await Send(Kinds.PersonInput, dana, click)).Code);
        Assert.Equal((true, 0), (world.Form.Signed, world.Form.Acts));
        Assert.Equal("ok", (await Send(Kinds.PersonEnd, dana)).Code);
        Assert.Equal("verified:ok", await world.ActAsync(seq++, World.Write()));

        // Somebody at the computer comes first, and what they hold is not given back from afar.
        await Send(Kinds.PersonBegin, dana);
        world.Agent.TakenOver();
        Assert.Equal("not_in_control", (await Send(Kinds.PersonInput, dana, click)).Code);
        Assert.Equal("not_in_control", (await Send(Kinds.PersonEnd, dana)).Code);
        Assert.Equal("human_takeover", (await Send(Kinds.PersonBegin, dana)).Code);
        Assert.Equal("here", (await Send(Kinds.ViewFrame, dana)).Frame!.Holder);

        world.LiveView = Live.Watch;
        await world.Agent.SyncAsync(default);
        world.Agent.Resume();
        Assert.Equal("live_view_off", (await Send(Kinds.PersonBegin, dana)).Code);
        world.LiveView = Live.Off;
        await world.Agent.SyncAsync(default);
        Assert.Equal("live_view_off", (await Send(Kinds.ViewFrame, dana)).Code);

        await world.Agent.SyncAsync(default);
        Assert.Equal(1, world.Kept.Count(receipt => receipt.Event == "watched"));
        Assert.Contains(world.Kept, receipt => receipt is { Event: "person.input", Code: "ok", Action: "click", Person: "user:12" });
        await world.DisposeAsync();
    }

    [Fact]
    public async Task A_person_at_the_computer_takes_over_locks_or_stops_and_only_they_give_it_back()
    {
        var world = await StartAsync();
        world.Person.Touch();
        world.Agent.TakenOver();
        Assert.Equal("refused:human_takeover", await world.ActAsync(2, World.Write()));
        Assert.Equal("refused:human_takeover", await world.CodeAsync(world.Command(3, new DesktopCommand(Kinds.Windows))));
        world.Agent.Resume();
        Assert.Equal("verified:ok", await world.ActAsync(4, World.Write()));

        world.Agent.SessionLocked();
        Assert.Equal("http_409", (await Assert.ThrowsAsync<ProtocolException>(() => world.ActAsync(5, World.Write("b")))).Code);
        world.Agent.SessionUnlocked();
        // Unlocking does not bring the old run back.
        Assert.Equal("refused:lease_unknown", await world.ActAsync(6, World.Write("b")));

        await world.Agent.StopHereAsync();
        Assert.False(world.Tunnel.Connected);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => world.ActAsync(7, World.Write("b")));
        await world.RestartAsync();
        Assert.Equal(AgentStates.Stopped, world.Agent.State);
        Assert.False(world.Tunnel.Connected);
        await world.Agent.TurnOnAsync(default);
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-2")));
        Assert.Equal("First entry", world.Form.Note);
        await world.DisposeAsync();
    }

    [Theory]
    [InlineData("answer_lost")]
    [InlineData("nothing_shown")]
    [InlineData("typed_over")]
    [InlineData("patient_changed")]
    public async Task An_unproved_action_stops_all_further_ones_until_a_person_has_checked(string fault)
    {
        var world = await StartAsync();
        switch (fault)
        {
            case "answer_lost": world.Form.LoseAnswer = true; break;
            case "nothing_shown": world.Form.Swallows = true; break;
            case "typed_over": world.Form.BeforeAct = world.Person.Touch; break;
            case "patient_changed": world.Form.BeforeAct = () => world.Form.PersonName = "Rosa Synthetic"; break;
        }
        Assert.StartsWith("uncertain:", await world.ActAsync(2, World.Write()), StringComparison.Ordinal);
        (world.Form.LoseAnswer, world.Form.Swallows, world.Form.BeforeAct, world.Form.PersonName, world.Form.Note) = (false, false, null, "Testa Synthetic", "");
        Assert.Equal("refused:check_needed", await world.ActAsync(3, World.Write()));
        await world.RestartAsync();
        Assert.Equal("refused:check_needed", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-2")));
        world.Agent.CheckedByPerson();
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-3")));
        Assert.Equal("verified:ok", await world.ActAsync(2, World.Write(), lease: "lease-3"));
        Assert.Equal(2, world.Form.Acts);
        await world.DisposeAsync();
    }

    [Fact]
    public async Task What_a_person_here_says_stands_however_close_Belay_comes()
    {
        var world = await StartAsync();
        // Belay ends its task and asks for another. The person's Pause is still there, and only they lift it.
        world.Agent.Pause();
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(2, new DesktopCommand(Kinds.LeaseRelease))));
        Assert.Equal("paused", world.Agent.Status().Hold);
        Assert.Equal("refused:paused_here", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-2")));
        world.Agent.Resume();
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-3")));

        // "I've checked it" for a step that is still being made: what comes of it is not known yet.
        (world.Form.Swallows, world.Form.BeforeAct) = (true, world.Agent.CheckedByPerson);
        Assert.StartsWith("uncertain:", await world.ActAsync(2, World.Write(), lease: "lease-3"), StringComparison.Ordinal);
        Assert.True(world.Agent.Status().CheckNeeded);
        (world.Form.Swallows, world.Form.BeforeAct) = (false, null);
        world.Agent.CheckedByPerson();

        // Somebody asks to take over and may not. Belay's work is not held up by the asking.
        world.LiveView = Live.Watch;
        await world.Agent.SyncAsync(default);
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-4")));
        Assert.Equal("refused:live_view_off", await world.CodeAsync(
            world.Command(2, new DesktopCommand(Kinds.PersonBegin), "lease-4", person: world.As("user:12", lease: "lease-4"))));
        Assert.Equal("verified:ok", await world.ActAsync(3, World.Write("Third"), lease: "lease-4"));

        // Stopped while the clinic had it paused. The clinic going on is not the person turning it on.
        world.Status = "suspended";
        await world.Agent.SyncAsync(default);
        await world.Agent.StopHereAsync();
        world.Status = "active";
        await world.Agent.SyncAsync(default);
        Assert.Equal((AgentStates.Stopped, false), (world.Agent.State, world.Tunnel.Connected));
        await world.DisposeAsync();
    }

    [Fact]
    public async Task What_a_person_blocked_and_cannot_be_read_stops_everything_and_they_are_told()
    {
        var world = await StartAsync(lease: false);
        world.Agent.BlockHere([new Block("words", "payroll")]);
        world.Store.Write("blocked-here", "{"u8.ToArray());
        await world.Agent.DisposeAsync();
        await using var agent = world.NewAgent();
        await agent.StartAsync(default);
        Assert.Equal(AgentStates.Broken, agent.State);
        world.Unpaired();
        await agent.EnrollAsync("Front desk", default);
        for (var i = 0; i < 100 && agent.State == AgentStates.Enrolling; i++) await Task.Delay(50);
        Assert.Equal((AgentStates.On, "blocks_lost"), (agent.State, agent.Status().EnrollmentProblem));
        agent.BlockHere([new Block("words", "payroll")]);
        Assert.Null(agent.Status().EnrollmentProblem);
        await world.DisposeAsync();
    }

    [Fact]
    public async Task The_clinics_own_lists_hold_whatever_a_command_calls_the_control()
    {
        // Regression, 22 December 2026: in Chrome the list said "edit" and Windows says "textbox", and Belay typed in it.
        var world = await StartAsync(set => (set.Never, set.AskBefore) = ([new("button", "comment")], [new("menuitem", "Save", "Toolbar")]));
        Assert.Equal("refused:control_denied", await world.ActAsync(2, World.Write()));
        Assert.Equal("refused:control_denied", await world.ActAsync(3, World.Write() with { Control = new ControlLocator("field", "Comment", "Plain Form") }));
        Assert.Equal("refused:approval_required", await world.ActAsync(4, World.Press("Save", "Saved")));
        Assert.Equal("verified:ok", await world.ActAsync(5, World.Press("Submit form", "Submitted")));
        await world.DisposeAsync();
    }

    [Theory]
    [InlineData("chrome.exe", "ok:ok")]
    [InlineData("msedge.exe", "ok:ok")]
    // Ways into everything else stay shut, whatever an administrator chooses.
    [InlineData("powershell.exe", "none")]
    [InlineData("mstsc.exe", "none")]
    public async Task A_browser_is_used_where_an_administrator_allows_it(string program, string code)
    {
        var world = await StartAsync(set => set.Person.Executable = program);
        var windows = new DesktopCommand(Kinds.Windows);
        // Not on the list yet.
        Assert.Empty((await world.SendAsync(world.Command(2, windows))).Windows!);
        world.AllowedExecutable = program;
        await world.Agent.SyncAsync(default);
        var seen = await world.SendAsync(world.Command(3, windows));
        Assert.Equal(code == "ok:ok" ? 1 : 0, seen.Windows!.Count);
        if (code == "ok:ok") Assert.Equal("verified:ok", await world.ActAsync(4, World.Write()));
        await world.DisposeAsync();
    }

    [Fact]
    public async Task Only_what_the_clinic_allows_leaves_the_computer()
    {
        var open = await StartAsync();
        var read = new DesktopCommand(Kinds.Window, Observe: new ObserveTerms("form", "root-form"));
        var nodes = (await open.SendAsync(open.Command(2, read))).Nodes!;
        Assert.Contains(nodes, node => node.Value == "Testa Synthetic");
        Assert.All(nodes.Where(node => node.Name is "Locker" or "Password" or "Card on file"), node => Assert.True(node is { Withheld: true, Value: null }));
        Assert.Equal(3, nodes.Count(node => node.Withheld));
        // The same window, now owned by a program that only took the allowed one's name.
        open.Person.Publisher = "00FF00FF00FF00FF00FF00FF00FF00FF00FF00FF";
        Assert.Empty((await open.SendAsync(open.Command(3, new DesktopCommand(Kinds.Windows)))).Windows!);
        Assert.Equal("refused:app_not_allowed", await open.CodeAsync(open.Command(4, read)));
        await open.DisposeAsync();

        // Belay signed a policy that allows a command window, and the window is really there. Still no.
        var shell = await StartAsync(world => world.AllowedExecutable = world.Person.Executable = "powershell.exe");
        Assert.Equal("refused:app_not_allowed", await shell.CodeAsync(shell.Command(2, read)));
        await shell.DisposeAsync();

        var closed = await StartAsync(world => world.Values = false);
        var answer = await closed.SendAsync(closed.Command(2, read));
        var text = Encoding.UTF8.GetString(Wire.Encode(answer));
        Assert.All(World.Private, value => Assert.DoesNotContain(value, text, StringComparison.Ordinal));
        Assert.Contains(answer.Nodes!, node => node.Name == "Sign form");
        await closed.DisposeAsync();
    }

    [Fact]
    public async Task What_the_clinic_or_the_person_here_blocks_is_neither_shown_nor_used()
    {
        var world = await StartAsync(world => world.Form.Payroll = true);
        var read = new DesktopCommand(Kinds.Window, Observe: new ObserveTerms("form", "root-form"));
        var windows = new DesktopCommand(Kinds.Windows);
        async Task<string> Shown(long seq) => Encoding.UTF8.GetString(Wire.Encode(await world.SendAsync(world.Command(seq, read))));
        Assert.Contains("9,120.00", await Shown(2), StringComparison.Ordinal);

        // By its words, wherever they are: the section and all in it, and the whole of the row they stand in.
        world.Agent.BlockHere([new Block("words", "payroll")]);
        Assert.Equal("refused:paused_here", await world.CodeAsync(world.Command(3, read)));
        world.Agent.Resume();
        var text = await Shown(4);
        Assert.All(new[] { "Payroll", "Open run", "9,120.00" }, word => Assert.DoesNotContain(word, text, StringComparison.Ordinal));
        Assert.Contains("Sign form", text, StringComparison.Ordinal);
        Assert.Equal("refused:blocked", await world.ActAsync(5, World.Press("Open run", "Opened")));
        Assert.Equal("refused:blocked", await world.ActAsync(6, World.Press("Payroll", "Opened")));
        Assert.Equal("verified:ok", await world.ActAsync(7, World.Write()));

        // The clinic's own list, on top. Neither side's lifts the other's, and the person's stays through a restart.
        world.ClinicBlocks = [new Block("words", "Submit form")];
        await world.RestartAsync();
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire, lease: "lease-2")));
        Assert.Equal("refused:blocked", await world.ActAsync(2, World.Press("Submit form", "Submitted"), lease: "lease-2"));
        Assert.Equal("refused:blocked", await world.ActAsync(3, World.Press("Open run", "Opened"), lease: "lease-2"));

        // A window by its title, and a program by its file, are not there at all.
        foreach (var block in new[] { new Block("words", "plain form"), new Block("program", "plainform.EXE") })
        {
            world.Agent.BlockHere([block]);
            world.Agent.Resume();
            var seq = block.Kind == "words" ? 4 : 6;
            Assert.Equal("refused:blocked", await world.CodeAsync(world.Command(seq, windows, "lease-2")));
            Assert.Equal("refused:blocked", await world.CodeAsync(world.Command(seq + 1, read, "lease-2")));
        }
        Assert.Equal(1, world.Form.Acts);
        // The record says that the list changed and never what is on it.
        await world.Agent.SyncAsync(default);
        Assert.Contains(world.Kept, item => item is { Event: "blocks_changed", Code: "by_person" });
        Assert.DoesNotContain("ayroll", Encoding.UTF8.GetString(Wire.Encode(world.Kept)), StringComparison.Ordinal);
        await world.DisposeAsync();
    }

    [Fact]
    public async Task Revoking_ends_access_and_forgets_the_keys_and_a_denied_computer_never_had_any()
    {
        var world = await StartAsync();
        world.Status = "revoked";
        await world.Agent.SyncAsync(default);
        Assert.Equal(AgentStates.Revoked, world.Agent.State);
        Assert.False(world.Tunnel.Connected);
        Assert.Null(world.Store.Read("device-secrets"));
        Assert.Contains("revoked", (await File.ReadAllLinesAsync(world.Receipts)).Select(line =>
            Wire.Decode<ReceiptBody>(Wire.UnB64(Wire.Decode<SignedEnvelope>(Encoding.UTF8.GetBytes(line)).Payload)).Event));
        await world.DisposeAsync();

        var denied = new World { Decision = "deny" };
        await denied.InitializeAsync();
        Assert.Equal((AgentStates.NotEnrolled, "denied"), (denied.Agent.State, denied.Agent.Status().EnrollmentProblem));
        Assert.Null(denied.Store.Read("device-secrets"));
        await denied.DisposeAsync();
    }

    [Fact]
    public async Task A_computer_that_loses_its_connection_as_it_is_approved_is_still_connected()
    {
        var world = new World { SyncsLost = 1 };
        await world.InitializeAsync();
        // Long enough for another poll, which Belay would answer "expired": the enrollment was already collected.
        await Task.Delay(1500);
        Assert.Equal((AgentStates.On, null), (world.Agent.State, world.Agent.Status().EnrollmentProblem));
        await Task.WhenAll(world.Agent.SyncAsync(default), world.Agent.SyncAsync(default));
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire)));
        await world.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_keys_replace_the_old_ones_even_when_the_answer_is_lost(bool lost)
    {
        var world = await StartAsync(lease: false);
        var before = world.Store.Read("device-secrets");
        (world.Rotate, world.LoseRotationAnswer) = (true, lost);
        await world.Agent.SyncAsync(default);
        if (lost) await Assert.ThrowsAsync<HttpRequestException>(() => world.Agent.SyncAsync(default));
        world.LoseRotationAnswer = false;
        await world.Agent.SyncAsync(default);
        Assert.NotEqual(before, world.Store.Read("device-secrets"));
        Assert.Null(world.Store.Read("device-secrets-pending"));
        // The listener now serves the new certificate and the endpoint still works.
        Assert.Equal("ok:ok", await world.CodeAsync(world.Command(1, World.Acquire)));
        await world.DisposeAsync();
    }

    [Fact]
    public async Task An_edited_record_is_noticed_and_an_old_or_changed_update_is_not_installed()
    {
        var world = await StartAsync(lease: false);
        var msi = "synthetic installer"u8.ToArray();
        SignedEnvelope Offer(string version, long sequence, long life = 60_000, SigningKey? key = null) =>
            (key ?? world.Belay).Sign(Domains.Update, new UpdateManifest(
                1, version, sequence, "https://updates.test/a.msi", Digests.Sha256Hex(msi), msi.Length, "AA", World.Now + life, ""));
        var updates = new UpdateVerifier(world.Store, new Dictionary<string, byte[]> { [world.Belay.KeyId] = world.Belay.PublicKey }, new Version(0, 1, 0));
        string Code(SignedEnvelope offer) => Assert.Throws<ProtocolException>(() => updates.Check(offer, World.Now)).Code;
        Assert.Equal("update_not_newer", Code(Offer("0.0.9", 5)));
        Assert.Equal("update_expired", Code(Offer("0.2.0", 5, life: -1)));
        Assert.Equal("key_unknown", Code(Offer("0.2.0", 5, key: new SigningKey(new byte[32]))));
        var manifest = updates.Check(Offer("0.2.0", 5), World.Now);
        using (var other = new MemoryStream("synthetic installeR"u8.ToArray()))
            Assert.Equal("update_file_mismatch", (await Assert.ThrowsAsync<ProtocolException>(() => updates.AcceptAsync(manifest, other, default))).Code);
        using (var right = new MemoryStream(msi)) await updates.AcceptAsync(manifest, right, default);
        // Rollback: validly signed, newer than what runs, older than what was accepted.
        Assert.Equal("update_not_newer", Code(Offer("0.1.5", 4)));

        await world.Agent.DisposeAsync();
        var lines = await File.ReadAllLinesAsync(world.Receipts);
        await File.WriteAllLinesAsync(world.Receipts, lines[..^1]);
        await using (var agent = world.NewAgent())
        {
            await agent.StartAsync(default);
            Assert.Equal(AgentStates.Broken, agent.State);
        }
        await world.DisposeAsync();
    }
}
