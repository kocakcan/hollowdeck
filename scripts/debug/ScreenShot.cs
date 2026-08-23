using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Hollowdeck.Combat;
using Hollowdeck.Data;
using Hollowdeck.Events;
using Hollowdeck.Map;
using Hollowdeck.Run;
using Hollowdeck.UI;

namespace Hollowdeck.Debug;

// Screenshots any screen in the game, on demand, with realistic data already
// seeded into the global statics that screen's _Ready reads. This is the
// "look at what I just changed" loop: every screen here is a real .tscn
// instantiated exactly the way RunManager.ChangeScreen would, so what lands
// in the PNG is what a player would see.
//
// Run WINDOWED (not --headless) - the dummy renderer --headless forces makes
// GetViewport().GetTexture() come back empty, the same constraint
// ArtScreenshot/AnimationScreenshot/StyleReferenceScreen already document:
//
//   dotnet build
//   /Applications/Godot_mono.app/Contents/MacOS/Godot --path . \
//       scenes/debug/ScreenShot.tscn -- shop reward unlocks
//
// -> user://shot_<name>.png each (~/Library/Application Support/Godot/
// app_userdata/Hollowdeck/ on macOS). No screen names = shoot all of them.
//
// Adding a screen is one arm in Fixtures below plus its scene path.
public partial class ScreenShot : Node
{
    // Deliberately fixed rather than time- or run-seeded: the shop's stock,
    // the treasure relic and the rolled event all come from RngStreams.Shop,
    // so without a pinned seed two runs of the same command produce
    // different screenshots and a visual diff can't tell a real change from
    // a different roll.
    private const int FixtureSeed = 4242;

    // Frames to wait before capturing. Higher than ArtScreenshot's 20
    // because that isn't enough for CombatScreen: the opening hand's draw
    // tween is 0.28s per card plus a per-card stagger, so a 20-frame wait
    // catches the fan still flying in and the cards overlapping. ~1s covers
    // the whole cascade on every screen.
    private const int SettleFrames = 60;

    // Screens that write to the player's real save just by being loaded.
    // RunEndScreen banks a run result and deletes the in-progress save;
    // MetaProgressionManager's own autoload _Ready can rewrite the meta save
    // (a version migration) before any of this code runs. BackupSaves/
    // RestoreSaves below wrap the whole session so shooting a screen can
    // never cost the player progress.
    private static readonly string[] ProtectedSaves =
    {
        "user://meta_progression.json",
        "user://run_save.json",
    };

    // AfterReady runs once the screen's _Ready has finished building itself,
    // for state that only exists after that point - CombatScreen constructs
    // its PlayerCombatant/EnemyCombatants in _Ready, so a fixture can't seed
    // their statuses up front the way it seeds RunState.
    private record Fixture(string ScenePath, Action Seed, Action<Node>? AfterReady = null);

    private static readonly Dictionary<string, Fixture> Fixtures = new()
    {
        ["combat"] = new("res://scenes/CombatScreen.tscn", SeedCombat, AfterCombatReady),
        ["reward"] = new("res://scenes/RewardScreen.tscn", SeedReward),
        // The same screen after a boss that ended an act, which retitles it and
        // adds a line naming the next act and the max-HP bonus and heal that
        // clearing one grants. That line is the longest string the title block
        // ever holds, so this is where it would run into the deck button or
        // wrap into the cards.
        ["rewardactclear"] = new("res://scenes/RewardScreen.tscn", SeedActClearedReward),
        // The card row's second line carrying a live skip streak, at the cap -
        // the longest form the line takes, since that is the only rung that
        // also prints "(max)". Plain "reward" is the same row at rung 0, which
        // is the other string it can hold ("Skip to sharpen the next offer");
        // between them the two shots cover both. Worth a fixture of its own
        // because the line shares its row with the name above it and the odds
        // are the one part that grows as the ladder is retuned.
        ["rewardskip"] = new("res://scenes/RewardScreen.tscn", SeedSkipStreakReward),
        // The list at its fullest: gold, relic, potion and card all on offer at
        // once, which is what an elite that also dropped a potion pays. Seeded
        // with the longest potion name in the content, since a row's name and
        // its rules text share the width left over by the icon.
        ["rewardpotion"] = new("res://scenes/RewardScreen.tscn", SeedPotionReward),
        // The same list against a belt that is already full: the potion row
        // still renders, but it is refused. This is the state a screenshot is
        // worth most, because a disabled row under a dim is the half no
        // assertion can look at.
        ["rewardpotionfull"] = new("res://scenes/RewardScreen.tscn", SeedFullBeltPotionReward),
        // The card fan, which is a modal over the list rather than the screen
        // itself now - so it is only reachable by pressing its row, and the
        // thing to look at is whether the list reads correctly *through* the
        // dim behind it.
        ["rewardcards"] = new("res://scenes/RewardScreen.tscn", SeedPotionReward, OpenRewardCards),
        // The boss relic picker, the overlay's second view - three tiles where
        // the card fan puts three cards. Seeded with the longest Boss-tier
        // description in the content (Reaper's Tally, 82 characters against the
        // next longest 58), because a tile is 224px wide and its rules text is
        // the only thing in the picker that can outgrow it. The fan's own worst
        // case is a card's fixed frame; a tile grows downward instead, and three
        // tiles of different heights is what a screenshot has to rule out.
        ["rewardbossrelic"] = new("res://scenes/RewardScreen.tscn", SeedActClearedReward, OpenRewardRelics),
        ["shop"] = new("res://scenes/ShopScreen.tscn", SeedShop),
        // The shop's card-removal picker, which like the rest site's Smith and
        // the event grid is unreachable without the click. Seeded with a
        // deck deliberately wider than one row, since the thing worth looking
        // at is whether the grid wraps inside its ScrollContainer rather than
        // pushing the Cancel button off the bottom of the screen.
        ["shopremove"] = new("res://scenes/ShopScreen.tscn", SeedShopRemoval, OpenShopRemoval),
        // The shop's worst case, which plain "shop" (one relic) cannot show,
        // and a bug that shipped: this screen's card row is four 176px cards
        // centred on the design width, so it starts at x=194, while the
        // run-status block's relic grid ran to x=280 at ScreenChrome's shared
        // six-column default - the relic icons were painted over the first
        // card's name banner, and a playtest screenshot is how it was found.
        // The shop asks for three columns now. Same 13 relics as mapfull, for
        // the same reason: it is the haul that wraps the grid to its tallest.
        ["shopfull"] = new("res://scenes/ShopScreen.tscn", SeedCrowdedShop),
        ["map"] = new("res://scenes/MapScreen.tscn", SeedMap),
        // One map + one boss fight per later act: each act has its own title,
        // backdrop tint, boss sprites and floor count, and none of that is
        // visible from act 1's shots. Act 3's map is also the longest (10
        // floors), which is where node layout runs out of horizontal room first.
        ["map2"] = new("res://scenes/MapScreen.tscn", () => SeedActMap(1)),
        ["map3"] = new("res://scenes/MapScreen.tscn", () => SeedActMap(2)),
        // The map's worst case, which none of the three above can show because
        // none of them carries a relic: ScreenChrome wraps the relic grid 6 to
        // a row, and the block grows downward out of the corner into the node
        // band. Act 3 for the same reason map3 is act 3 - the longest map puts
        // the most floors under the block. MapScreen.BandTop is what keeps them
        // apart, and this is the only shot that can tell whether it worked.
        ["mapfull"] = new("res://scenes/MapScreen.tscn", SeedCrowdedMap),
        ["combat2"] = new("res://scenes/CombatScreen.tscn", () => SeedActBossCombat(1)),
        ["combat3"] = new("res://scenes/CombatScreen.tscn", () => SeedActBossCombat(2)),
        // The HUD's worst case, which "combat" (2 enemies, 1 relic) can't
        // show: the widest encounter beside a late-run relic collection. The
        // relic bar used to grow rightward across the enemy row from 5 relics
        // on, painting over the leftmost enemy - and with it the target-lock
        // glow, which is that enemy's own background.
        ["combatfull"] = new("res://scenes/CombatScreen.tscn", SeedCrowdedCombat, AfterCombatReady),
        // The four telegraph shapes plain "combat" cannot show, since both of
        // its enemies attack: a multi-hit count, a non-Strength buff, a Debuff
        // intent, and a sleeper's Dormant row - the one intent that is not
        // aimed at the player, and the one whose icon has to stay separable
        // from the buff arrow it sits two columns away from. Its locked enemy
        // also carries a status, which is what makes this the shot of the hover
        // panel's combined form: move, keywords, then what the creature holds.
        ["combatintents"] = new("res://scenes/CombatScreen.tscn", SeedIntentCombat, ShowNewIntents),
        ["combatsummon"] = new("res://scenes/CombatScreen.tscn", SeedSummonCombat, ShowFullRoster),
        // Both status panels at once, which is this screen's worst case for
        // them and the only thing that says whether the placement works. The
        // player's is the one anchor in the game that needed HoverTooltip
        // .BelowAnchor: it hangs off the bottom of the top-left column, so an
        // AboveAnchor panel would paint over the gold chip and the relic grid
        // the player may be reading it beside. Five statuses is the tallest
        // stack a run realistically reaches, and the question a shot answers is
        // whether that stack still clears the hand.
        //
        // The enemy's is the *combined* panel - telegraph, its keywords, then
        // what the creature is holding - which is the other half of this change
        // and cannot be told apart from the old intent-only panel by any
        // assertion about its box count.
        ["combatstatuses"] = new("res://scenes/CombatScreen.tscn", SeedCombat, ShowStatusPanels),
        // Card inspect, held open. The peek is what replaced the hover bump's
        // 1.15x scale, so this is the shot that says whether the replacement
        // reads - and it is the only combat fixture where anything covers the
        // enemy row on purpose, which is the trade the centred placement makes.
        ["combatinspect"] = new("res://scenes/CombatScreen.tscn", SeedCombat, OpenCardInspect),
        // AwaitingTarget, which no other combat shot enters and which is the
        // only state TargetHintLabel is visible in. The hint used to be pinned
        // inside the enemy row, so aiming a potion wrote its instructions
        // across the name and HP bar of the enemy being aimed at - i.e. the
        // one thing the player was looking at. Its band is narrow (between the
        // enemy row's bottom and the top of the fan), so this is the shot that
        // says whether one line still fits it.
        ["combattarget"] = new("res://scenes/CombatScreen.tscn", SeedTargetingCombat, AimAPotion),
        // The Phase 7 card vocabulary in a hand: both unplayable frames, the
        // three keyword sentences, and an X-cost badge. No AfterReady - these
        // have to read correctly *before* anything is played.
        ["combatvocab"] = new("res://scenes/CombatScreen.tscn", SeedVocabularyCombat),
        // The pile popup is spawned on demand by DeckViewButtons rather than
        // being a screen of its own, so it needs a host screen plus the click
        // that opens it. Deck is deliberately larger than one row of the grid,
        // since the thing worth looking at is how the columns pack.
        ["deckpopup"] = new("res://scenes/MapScreen.tscn", SeedDeckPopup, OpenDeckPopup),
        // The cross-screen fade, held at a fixed alpha over a real screen.
        // Deliberately not the live tween: 60 settle frames is longer than the
        // whole transition, so a real Play() would always be captured already
        // finished. TransitionSmokeTest proves the alpha ramps; this shot is
        // for the thing a test cannot see - that the cover spans the viewport
        // and sits above the screen's own chrome, pile counters included.
        ["fade"] = new("res://scenes/MapScreen.tscn", SeedMap, HoldFadeMidway),
        ["rest"] = new("res://scenes/RestScreen.tscn", SeedRest),
        // The rest site's second view, reached by pressing Smith. It renders
        // real CardViews now rather than stacked text rows, so it is a layout
        // that can overflow and needs looking at - and it is unreachable
        // without the click, same as the deck popup above.
        ["restupgrade"] = new("res://scenes/RestScreen.tscn", SeedRestUpgrade, OpenRestUpgrade),
        ["treasure"] = new("res://scenes/TreasureScreen.tscn", SeedTreasure),
        ["event"] = new("res://scenes/EventScreen.tscn", SeedEvent),
        ["eventpicker"] = new("res://scenes/EventScreen.tscn", SeedEventPicker, OpenEventPicker),
        ["unlocks"] = new("res://scenes/MetaProgressionScreen.tscn", SeedUnlocks),
        ["library"] = new("res://scenes/LibraryScreen.tscn", SeedNothing),
        // The Relics pane, reached by pressing its category button - like the
        // rest site's Smith and the shop's card-removal grid, unreachable
        // without the click.
        ["libraryrelics"] = new("res://scenes/LibraryScreen.tscn", SeedNothing, OpenLibraryRelics),
        // The click-to-inspect popup, unreachable without the click - same
        // shape as restupgrade/libraryrelics above.
        ["libraryinspectcard"] = new("res://scenes/LibraryScreen.tscn", SeedNothing, OpenLibraryInspectCard),
        ["libraryinspectrelic"] = new("res://scenes/LibraryScreen.tscn", SeedNothing, OpenLibraryInspectRelic),
        ["runend"] = new("res://scenes/RunEndScreen.tscn", SeedRunEnd),
        ["mainmenu"] = new("res://scenes/MainMenu.tscn", SeedNothing),
        ["settings"] = new("res://scenes/SettingsScreen.tscn", SeedNothing),
        // The start-of-run screen, in all three of its states. Unlike every
        // other fixture these seed themselves by *searching* for a seed that
        // offers the shape each shot is about, rather than pinning one: the
        // three tiles are a draw off the seed, so a pinned seed would quietly
        // start shooting the wrong view the first time the pool is re-authored.
        ["runsetup"] = new("res://scenes/RunSetupScreen.tscn", SeedRunSetup),
        // The claimed state: the offers gone, the result line and Begin up, and
        // the seed row locked behind it - which is the thing worth looking at,
        // since "locked" here is a read-only LineEdit and nothing else on this
        // screen has ever been greyed.
        ["runsetupresult"] = new("res://scenes/RunSetupScreen.tscn",
            SeedRunSetupPlain, OpenRunSetupResult),
        // The card grid a remove/upgrade blessing opens, unreachable without
        // the click - same shape as restupgrade and eventpicker above.
        ["runsetuppicker"] = new("res://scenes/RunSetupScreen.tscn",
            SeedRunSetupPicker, OpenRunSetupPicker),
        // The ascension row at its worst case, which is the top rung: every
        // knob turned, so the derived summary line is the longest it can ever
        // be, and the row is pushing the three tiles down toward the offers.
        // Plain `runsetup` above is the same screen with the row absent
        // entirely (a save that has never won), which is the other end - and
        // the one every existing fixture was shot at.
        ["runsetupascension"] = new("res://scenes/RunSetupScreen.tscn",
            SeedRunSetupAtTheTopRung),
    };

    public override async void _Ready()
    {
        CardDatabase.LoadAll();
        EnemyDatabase.LoadAll();
        ActDatabase.LoadAll();
        AscensionDatabase.LoadAll();
        RelicDatabase.LoadAll();
        PotionDatabase.LoadAll();
        EventDatabase.LoadAll();
        TipDatabase.LoadAll();
        BlessingDatabase.LoadAll();

        var requested = OS.GetCmdlineUserArgs().Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        var unknown = requested.Where(name => !Fixtures.ContainsKey(name)).ToList();
        if (unknown.Count > 0)
        {
            GD.PrintErr($"ScreenShot: unknown screen(s) {string.Join(", ", unknown)}. " +
                        $"Known: {string.Join(", ", Fixtures.Keys)}");
            GetTree().Quit(1);
            return;
        }

        var names = requested.Count > 0 ? requested : Fixtures.Keys.ToList();

        BackupSaves();
        try
        {
            foreach (var name in names)
            {
                await Shoot(name);
            }
        }
        finally
        {
            // finally, not just a trailing call: a screen that throws
            // mid-_Ready must still hand the player their save back.
            RestoreSaves();
        }

        GetTree().Quit();
    }

    private async Task Shoot(string name)
    {
        var fixture = Fixtures[name];

        // Re-seeded per screen, not once for the whole session, so shooting
        // "shop" alone and shooting "shop" as part of a full sweep produce
        // the same image - otherwise an earlier screen's rolls would shift
        // every later screen's.
        RngStreams.Init(FixtureSeed);
        ResetRunState();
        fixture.Seed();

        var screen = GD.Load<PackedScene>(fixture.ScenePath).Instantiate();
        AddChild(screen);
        fixture.AfterReady?.Invoke(screen);

        for (int i = 0; i < SettleFrames; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        string path = $"user://shot_{name}.png";
        GetViewport().GetTexture().GetImage().SavePng(path);
        GD.Print($"saved {path}");

        RemoveChild(screen);
        screen.QueueFree();

        // The card-inspect peek parents itself to GetTree().CurrentScene, the
        // way HoverTooltip does and for the same anti-clipping reason. In the
        // running game that *is* the screen, so ChangeSceneToFile takes the
        // peek with it. Here it is this harness, which outlives every fixture -
        // so without this the peek raised by "combatinspect" was still on
        // screen for whatever was shot next. Caught by looking at the PNGs.
        CardInspectView.Dismiss();
    }

    // A believable mid-run baseline every fixture starts from and then
    // overrides only what it cares about. Deliberately not RunState
    // .InitNewRun(), which would also regenerate the map off RngStreams.Map
    // and reset the stats block each fixture is trying to set.
    private static void ResetRunState()
    {
        // The fade overlay lives on the RunManager autoload, so unlike the
        // screen itself it survives from one shot to the next - without this
        // the "fade" fixture would tint every screen shot after it.
        var cover = RunManager.Instance.Fade.GetNode<ColorRect>("Cover");
        cover.Visible = false;
        cover.Color = new Color(cover.Color, 0f);

        // Same reason as the cover above: RewardContext is a static that
        // outlives a shot, so without this the act-cleared banner would leak
        // onto every reward-screen shot taken after "rewardactclear", and the
        // potion tile onto every one taken after "rewardpotion".
        RewardContext.ActCleared = null;
        RewardContext.PotionDrop = null;
        RewardContext.Claimed.Clear();
        // The relic offer was the one field this block never cleared, which was
        // harmless only because every reward fixture happened to overwrite it.
        // A boss's three offers would otherwise leak into the next reward shot
        // and turn its one-relic row into a picker.
        RewardContext.RelicChoices = new List<RelicDefinition>();

        // Third instance of the same leak, and the first one that reaches disk.
        // The MetaProgressionManager autoload outlives a shot like the two
        // statics above, and `runsetupascension` seeds itself by *writing* a
        // meta save with the whole ladder climbed - so without this every
        // fixture shot after it renders against a save that has won twenty
        // times. Measured: it turned plain `runsetup`'s absent ascension row
        // into "ASCENSION 20".
        //
        // Restoring from the session backup rather than to a fixed default,
        // because "what the player actually had" is the baseline every other
        // fixture has always been shot against.
        RestoreMetaSaveFromBackup();

        RunState.Gold = 129;
        RunState.PlayerMaxHp = 50;
        RunState.PlayerCurrentHp = 34;
        RunState.Deck = new List<CardDefinition>
        {
            CardDatabase.Get("strike"), CardDatabase.Get("strike"), CardDatabase.Get("strike"),
            CardDatabase.Get("defend"), CardDatabase.Get("defend"), CardDatabase.Get("bash"),
            CardDatabase.Get("cleave"), CardDatabase.Get("flex"),
        };
        RunState.Relics = new List<RelicInstance> { new(RelicDatabase.Get("second_wind")) };
        RunState.Potions = new List<PotionInstance> { new(PotionDatabase.Get("healing_potion")) };
        RunState.Stats = new RunStats();
        RunState.ActIndex = 0;
        // Same reason as the cover and RewardContext above, one static further
        // out: the streak lives on RunState, so without this the capped rung
        // "rewardskip" seeds would leak onto every reward shot taken after it
        // and rewrite the card row's second line in all of them.
        RunState.CardSkipStreak = 0;
        RunState.MapNodes = new List<MapNode>();
        RunState.CurrentNodeId = "";
        RunState.VisitedNodeIds = new HashSet<string>();
    }

    private static void SeedNothing() { }

    // ------------------------------------------------------------ run setup

    // The screen reads RunManager.RunSeed and draws its offers off
    // RngStreams.Shop, so BeginRun is how a fixture puts it in a known state -
    // and it is the same call the real MainMenu makes, so nothing here is a
    // test-only path.
    private static void SeedRunSetup() => RunManager.Instance.BeginRun(FixtureSeed);

    // Writes a meta save that has climbed the whole ladder, then begins a run
    // on the top rung so the toggle comes up already on.
    //
    // Writing the real save is safe here and only here: this harness copies
    // meta_progression.json aside before any fixture runs and restores it in a
    // finally, which is the same protection that lets `runend` bank a run
    // result. Do not lift this into a smoke test - there it would eat the
    // developer's unlocks, which is a bug this project has already shipped once.
    private static void SeedRunSetupAtTheTopRung()
    {
        int top = AscensionDatabase.MaxLevel;
        using (var file = FileAccess.Open(
                   "user://meta_progression.json", FileAccess.ModeFlags.Write))
        {
            file.StoreString($$"""
                { "saveVersion": 3, "totalProgress": 4000, "runsCompleted": 40,
                  "bestRunScore": 900, "ascensionLimit": {{top}}, "recentSeeds": [] }
                """);
        }

        MetaProgressionManager.Instance.LoadFrom("user://meta_progression.json");
        RunManager.Instance.BeginRun(FixtureSeed, top);
    }

    private static void SeedRunSetupPicker() => BeginFirstSeedOffering(HasPicker: true);

    private static void SeedRunSetupPlain() => BeginFirstSeedOffering(HasPicker: false);

    private static void BeginFirstSeedOffering(bool HasPicker)
    {
        for (int seed = 1; seed < 200; seed++)
        {
            RngStreams.Init(seed);
            if (BlessingDatabase.Offer(3, RngStreams.Shop).Any(IsPicker) != HasPicker) continue;
            RunManager.Instance.BeginRun(seed);
            return;
        }
        RunManager.Instance.BeginRun(FixtureSeed);
    }

    private static bool IsPicker(BlessingDefinition b) =>
        b.Outcomes.Any(s => EventOutcomeRegistry.PickerFor(s) is not null);

    private static void OpenRunSetupPicker(Node screen) => ActivateBlessingTile(screen, wantPicker: true);

    private static void OpenRunSetupResult(Node screen) => ActivateBlessingTile(screen, wantPicker: false);

    private static void ActivateBlessingTile(Node screen, bool wantPicker)
    {
        var grid = screen.GetNode<GridContainer>("CenterContainer/VBoxContainer/OfferGrid");
        foreach (var tile in grid.GetChildren().OfType<ActivatablePanel>())
        {
            var heading = tile.GetChild(0).GetChild<Label>(0).Text;
            var blessing = BlessingDatabase.All.FirstOrDefault(b => b.Label == heading);
            if (blessing is null || IsPicker(blessing) != wantPicker) continue;

            tile._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false });
            return;
        }
    }

    // Exactly five cards, so DrawHand(5) draws the whole deck and the opening
    // hand is guaranteed rather than a lucky roll: Flex and Bash for
    // AfterCombatReady to spend, and Cleave/Whirlwind/Thunderclap left
    // standing as the cards whose text is being verified. Thunderclap is
    // deliberately the longest description in the game - two effects that both
    // hit every enemy, so it is the card that forces the "ALL enemies:" prefix
    // and the one the description box's single 16px size is tightest against.
    // Five is the hand size the fan layout is tuned for, so this stays a
    // representative layout shot.
    private static void SeedCombat()
    {
        CombatContext.EnemyDefinitionIds = new List<string> { "cultist", "slime" };
        CombatContext.IsElite = false;
        CombatContext.IsBoss = false;
        CombatContext.GoldReward = 30;
        RunState.Deck = new List<CardDefinition>
        {
            CardDatabase.Get("flex"), CardDatabase.Get("bash"), CardDatabase.Get("cleave"),
            CardDatabase.Get("whirlwind"), CardDatabase.Get("thunderclap"),
        };
    }

    // Every card the Phase 7 vocabulary added, in one hand. The four frames
    // this shot exists for cannot be asserted: a Curse and a Status card have
    // their own fills and no cost badge, an X card's badge reads "X" rather
    // than a number, and all four of the new keyword sentences have to fit the
    // same 200x160 description box as everything else. HandLayoutSmokeTest
    // catches truncation; only a shot catches "the fill is too close to Skill
    // to tell apart at a glance".
    private static void SeedVocabularyCombat()
    {
        CombatContext.EnemyDefinitionIds = new List<string> { "cultist", "slime" };
        CombatContext.IsElite = false;
        CombatContext.IsBoss = false;
        CombatContext.GoldReward = 30;
        // Exactly BaseHandSize cards, so the opening draw is the whole deck and
        // the shot cannot depend on the shuffle. Sunder and Blood Price are
        // left out: their new vocabulary is in the generated *text*, which
        // HandLayoutSmokeTest already gates, whereas these five are the ones
        // whose frames a test cannot see.
        RunState.Deck = new List<CardDefinition>
        {
            CardDatabase.Get("wound"), CardDatabase.Get("pain"),
            CardDatabase.Get("overload"), CardDatabase.Get("hold_fast"),
            CardDatabase.Get("mirage"),
        };
    }

    private static void SeedDeckPopup()
    {
        SeedMap();
        RunState.Deck = CardDatabase.All.Take(13).ToList();
    }

    private static void OpenDeckPopup(Node screen) => DeckViewButtons.OpenDeck(screen);

    private static void HoldFadeMidway(Node screen)
    {
        var cover = RunManager.Instance.Fade.GetNode<ColorRect>("Cover");
        cover.Visible = true;
        cover.Color = new Color(cover.Color, 0.62f);
    }

    // One shot of all three telegraph shapes the enemy vocabulary gained: a
    // multi-hit attack, a Buff naming a status that isn't Strength, and a
    // Debuff intent with no damage at all. Each label is derived from its
    // move's effects, so what needs looking at is whether the derived text
    // still fits an enemy's share of the row beside the icon and the badge -
    // the one thing no assertion covers.
    //
    // The moves are pinned rather than waited for: two of the three are
    // reachable on turn 1 only through a weighted roll, and a fixture that
    // shows a different intent depending on the seed is not a regression shot.
    private static void SeedIntentCombat()
    {
        SeedCombat();
        CombatContext.EnemyDefinitionIds = new List<string>
        {
            "drowned_thrall", "gaol_rat", "mire_leech", "gilded_husk",
        };
    }

    // Raised through CardView.BeginInspect rather than by constructing a
    // CardInspectView directly, so the fixture exercises the path both the
    // dwell and the held key take rather than a third one nothing uses.
    private static void OpenCardInspect(Node screen)
    {
        AfterCombatReady(screen);

        var hand = screen.GetNode<Control>("HandArea");
        foreach (var child in hand.GetChildren())
        {
            if (child is not CardView view) continue;
            view.BeginInspect();
            return;
        }
    }

    private static void ShowNewIntents(Node screen)
    {
        var pinned = new[] { "flailing_grasp", "bristle", "sap_will", "slumber" };
        foreach (var view in EnemyView.Instances)
        {
            var definition = view.Combatant.Definition;
            var move = definition.Moves.FirstOrDefault(m => pinned.Contains(m.MoveId));
            if (move is null) continue;
            view.Combatant.CurrentMove = move;
            view.Refresh();
        }

        // Target-lock an enemy so the shot also carries its intent hover panel -
        // the row's icon and number are only half the telegraph now, and the
        // prose half is the half a smoke test can only prove non-empty. Locking
        // is also how keyboard target-cycling raises it, so this is the real
        // path rather than a synthesised mouse event.
        //
        // The *first* enemy, not the last. HoverTooltip.BesideAnchor clamps back
        // inside the viewport rather than flipping to the other side, so on the
        // rightmost of four the panel lands over the name and HP bar of the very
        // enemy it is describing - which makes this shot unable to show what it
        // is for. That clamp is worth fixing on its own (it is reachable in a
        // real four-enemy fight, which a summon already produces); pinning the
        // fixture to a column with room beside it is not the fix for it.
        // And it carries a status, so the panel shows its *combined* form -
        // telegraph, the keywords that sentence uses, then what the creature is
        // actually holding. Statuses used to be a stock Godot TooltipText on the
        // icons, i.e. a second panel in a second medium; folding them in is what
        // this shot has to be able to show, and an enemy with none cannot.
        var locked = EnemyView.Instances.FirstOrDefault();
        locked?.Combatant.AddStatus(StatusType.Poison, 5);
        locked?.Refresh();
        locked?.SetTargetLocked(true);
    }

    // The roster at CombatManager.MaxEnemies, which is the widest the enemy row
    // will ever be asked to hold and a shape no static encounter in acts.json
    // can produce - it takes a summon to get there. Two things need looking at
    // and neither is assertable: whether four enemies still read as four
    // distinct columns once FitEnemiesToTheRow has narrowed them, and whether
    // the two new intent labels ("Acid Slime", "-25g") fit that narrower share
    // beside the icon and the debuff badge.
    //
    // Carries the full relic bar for the same reason combatfull does: the
    // leftmost enemy is closest to it at four, not three.
    private static void SeedSummonCombat()
    {
        SeedCrowdedCombat();
        CombatContext.EnemyDefinitionIds = new List<string> { "ward_acolyte", "gaol_rat", "slime" };
    }

    private static void ShowFullRoster(Node screen)
    {
        var combat = CombatManager.Instance;
        if (combat is null) return;

        combat.SummonEnemy("slime", 1);

        // SummonEnemy does not raise CombatantsChanged - the resolution site
        // that calls it does - so the fourth EnemyView only gets built once
        // something drives a refresh. Playing a card is that something, and it
        // is the real path rather than a poke at the view layer.
        var hand = combat.Player.Piles.Hand;
        if (hand.FirstOrDefault(c => c.Definition.Id == "flex") is { } flex) combat.TryPlayCard(flex);

        // Pinned rather than waited for: call_the_faithful is the acolyte's
        // opener and would be gone by the time a summon had actually happened,
        // and snatch_and_flee is four turns away. A fixture whose intents depend
        // on how far the fight has run is not a regression shot.
        var pinned = new[] { "call_the_faithful", "snatch_and_flee" };
        foreach (var view in EnemyView.Instances)
        {
            var move = view.Combatant.Definition.Moves.FirstOrDefault(m => pinned.Contains(m.MoveId));
            if (move is null) continue;
            view.Combatant.CurrentMove = move;
            view.Refresh();
        }

        // The escaping enemy's hover panel, which is where the prose half of
        // the telegraph lives ("Steals 25 Gold. Flees the fight.").
        EnemyView.Instances.FirstOrDefault(v => v.Combatant.Definition.Id == "gaol_rat")
            ?.SetTargetLocked(true);
    }

    private static void SeedCrowdedCombat()
    {
        SeedCombat();
        CombatContext.EnemyDefinitionIds = new List<string> { "rot_hound", "rot_hound", "ward_acolyte" };
        // Named rather than Take(8): this is the only fixture that renders a
        // full relic row at the 1x the HUD actually draws icons at, so it is
        // where new relic art gets looked at. Taking the first eight in file
        // order meant the newest five were the ones never shown.
        RunState.Relics = new[]
            {
                "ossuary_bell", "conduit_sigil", "rusted_portcullis", "palsy_shackle", "reapers_tally",
                "anchor_stone", "thorned_carapace", "vampire_fang",
            }
            .Select(id => new RelicInstance(RelicDatabase.Get(id))).ToList();
        RunState.Potions = PotionDatabase.All.Take(3).Select(p => new PotionInstance(p)).ToList();
    }

    // Card text depends on live combat state that a turn-1 fight doesn't have:
    // the player's Strength, and Vulnerable on the enemy being hit. Reached by
    // actually playing Flex and Bash through TryPlayCard rather than poking
    // statuses in directly - that fires the same events gameplay does, so the
    // hand re-renders exactly as it would mid-fight, and the shot can't show a
    // state the real game can't produce.
    //
    // Leaves: Strength 2 (every damage number buffed), Vulnerable 2 on the
    // cultist but not the slime (so an AllEnemies card prints a range), and
    // 1 energy (so Cleave is affordable and Whirlwind is dimmed).
    private static void AfterCombatReady(Node screen)
    {
        var combat = CombatManager.Instance;
        if (combat is null) return;

        var hand = combat.Player.Piles.Hand;
        if (hand.FirstOrDefault(c => c.Definition.Id == "flex") is { } flex) combat.TryPlayCard(flex);
        if (hand.FirstOrDefault(c => c.Definition.Id == "bash") is { } bash)
        {
            combat.TryPlayCard(bash, combat.Enemies.FirstOrDefault());
        }

        // Ritual is granted directly (Demon Form costs 2 and the turn-1 hand
        // has 1 energy left after Flex and Bash), but Metallicize is actually
        // played - and it has to be, not just granted. The status row is
        // rebuilt from CombatantsChanged, which only a real resolution fires;
        // granting both and stopping there left the HUD showing the row it
        // built before either existed.
        combat.Player.AddStatus(StatusType.Ritual, 2);

        // The four Phase 8 statuses, granted rather than played for the same
        // energy reason Ritual is. They are here because the status row is the
        // one place four new 20px icons can collide with each other or with the
        // seven that were already there, and a collision is invisible to every
        // assertion in the repo - PixelSpecSmokeTest proves each file exists and
        // conforms, not that the set reads apart at HUD size.
        //
        // Artifact goes on the enemy as well as the player: it is the only one
        // whose interesting case is an enemy holding it, and the enemy row draws
        // its statuses smaller than the player's HUD does.
        combat.Player.AddStatus(StatusType.Artifact, 1);
        combat.Player.AddStatus(StatusType.Thorns, 3);
        combat.Player.AddStatus(StatusType.Intangible, 2);
        combat.Player.AddStatus(StatusType.Plating, 4);
        combat.Enemies.FirstOrDefault()?.AddStatus(StatusType.Artifact, 2);

        // Played, not granted, and it has to be: the status row is rebuilt from
        // CombatantsChanged, which only a real resolution fires. Granting
        // everything above and stopping there left the HUD showing the row it
        // built before any of it existed.
        var metallicize = new CardInstance(CardDatabase.Get("metallicize"));
        combat.Player.Piles.Hand.Add(metallicize);
        combat.TryPlayCard(metallicize);

        // One of the new cards, so the shot carries a frame and a description
        // built from a status that did not exist last phase.
        combat.Player.Piles.Hand.Add(new CardInstance(CardDatabase.Get("hollow_form")));
        combat.Player.Piles.Hand.Add(new CardInstance(CardDatabase.Get("bramble_mail")));
    }

    private static void SeedReward()
    {
        RewardContext.GoldAwarded = 45;
        RewardContext.RelicChoices = new List<RelicDefinition> { RelicDatabase.Get("anchor_stone") };
        // One card of each type and each rarity, on purpose: the card frame
        // carries two independent channels (fill = CardType, border = Rarity)
        // and this is the only shot where all three fills and all three border
        // treatments are visible side by side. Twin Strike is a Common Attack,
        // Shrug It Off a Common Skill, Inflame a Rare Power - so a regression
        // in either channel shows up here rather than needing a lucky roll on
        // the shop screen.
        RewardContext.CardChoices = new List<CardDefinition>
        {
            CardDatabase.Get("twin_strike"), CardDatabase.Get("shrug_it_off"), CardDatabase.Get("inflame"),
        };
    }

    // The same offer after three declined rewards in a row. At the cap rather
    // than mid-ladder on purpose: it is the only rung whose line carries the
    // "(max)" suffix, so it is the widest the string ever gets. The rung is set
    // rather than the odds - the row computes those out of CardPool.WeightOf,
    // which is what stops this shot from agreeing with a table the game does
    // not play.
    private static void SeedSkipStreakReward()
    {
        SeedReward();
        RunState.CardSkipStreak = CardPool.MaxSkipStreak;
    }

    // A drop on offer beside the relic SeedReward already sets, so all four row
    // kinds are on screen at once. greater_block_potion is the longest potion
    // name in the content (19 characters), and it is an Uncommon - so the
    // rarity tint on the row's name is something other than the Common grey a
    // lucky roll would usually show.
    private static void SeedPotionReward()
    {
        SeedReward();
        RewardContext.PotionDrop = PotionDatabase.Get("greater_block_potion");
        RewardContext.Claimed.Clear();
    }

    // The same offer with nowhere to put it. Three potions is
    // RunState.MaxPotionSlots, so the row has to refuse the claim rather than
    // accepting a fourth the combat HUD would never draw.
    private static void SeedFullBeltPotionReward()
    {
        SeedPotionReward();
        RunState.Potions = new List<PotionInstance>
        {
            new(PotionDatabase.Get("fire_potion")),
            new(PotionDatabase.Get("block_potion")),
            new(PotionDatabase.Get("swift_potion")),
        };
    }

    // Presses the card row, which is the only way the fan is reachable now.
    private static void OpenRewardCards(Node screen)
    {
        var row = screen.FindChild(RewardScreen.RowName(RewardKind.Card), recursive: true, owned: false);
        (row as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    // The same, for the relic picker. Pressing the row is the only way in for a
    // three-offer reward, exactly as it is for the fan.
    private static void OpenRewardRelics(Node screen)
    {
        var row = screen.FindChild(RewardScreen.RowName(RewardKind.Relic), recursive: true, owned: false);
        (row as Button)?.EmitSignal(BaseButton.SignalName.Pressed);
    }

    // The three a boss offers, authored rather than sampled: RngStreams is
    // seeded to FixtureSeed so a draw would be reproducible, but it would also
    // change the day a Boss relic is added, and the point of the shot is the
    // longest rules text in the tier rather than whichever three came up.
    private static List<RelicDefinition> BossRelicChoices() => new()
    {
        RelicDatabase.Get("clockwork_gear"),
        RelicDatabase.Get("reapers_tally"),
        RelicDatabase.Get("hollow_crown"),
    };

    // Act 2 cleared, i.e. the widest case: the longest act name of the three
    // acts that can precede one, and both bonus terms present. Act 3 grants
    // neither and its boss never reaches this screen at all.
    private static void SeedActClearedReward()
    {
        SeedReward();
        RewardContext.GoldAwarded = 60;
        // A boss reward, so a Boss-tier relic - and a boss offers three of them
        // now, which makes this the shot of the "Choose a boss relic" row. The
        // picker itself is rewardbossrelic; this one is the list behind it.
        // SeedReward's anchor_stone is Common, and leaving it here would make
        // the one screenshot of a boss payout a picture of the thing relic
        // tiers exist to stop.
        RewardContext.RelicChoices = BossRelicChoices();
        var cleared = ActDatabase.At(1);
        var next = ActDatabase.At(2);
        RewardContext.ActCleared = new ActClear(
            ClearedNumber: 2, ClearedName: cleared.Name,
            NextNumber: 3, NextName: next.Name,
            TotalActs: ActDatabase.Count,
            MaxHpBonus: cleared.ClearMaxHpBonus, Healed: 20);
    }

    // Gold is set just above two card prices (50g each) and below a relic's
    // (150g) so the shot also exercises the affordability greying - the exact
    // state that was misread as a bug.
    private static void SeedShop() => RunState.Gold = 129;

    private static void SeedCrowdedShop()
    {
        SeedShop();
        RunState.Relics = RelicDatabase.All.Take(13).Select(r => new RelicInstance(r)).ToList();
    }

    // A boss, so the enemy row holds one wide column and the hint has the most
    // room to land on something it should not. The potion is aimed rather than
    // a card dragged because dragging needs a mouse the harness does not have,
    // and both paths enter the same AwaitingTarget sub-state.
    private static void SeedTargetingCombat()
    {
        SeedCombat();
        CombatContext.EnemyDefinitionIds = new List<string> { "crown_reaver" };
        CombatContext.IsBoss = true;
        RunState.Potions = new List<PotionInstance> { new(PotionDatabase.Get("fire_potion")) };
    }

    private static void AimAPotion(Node screen)
    {
        var combat = CombatManager.Instance;
        if (combat is null || RunState.Potions.Count == 0) return;
        // Returns false and parks in AwaitingTarget: a SingleEnemy potion
        // cannot resolve without a target, which is exactly the state wanted.
        combat.TryUsePotion(RunState.Potions[0]);

        // And lift the centre card, because the resting fan is not the worst
        // case for the band the hint sits in - a hovered or arrow-key-selected
        // card scales 1.15x about its own centre and paints at ZIndex 100, so
        // it reaches 18px above where it rests. Reaching the enemy with the
        // mouse after aiming means crossing the fan, so this is the ordinary
        // path through this state rather than a contrived one. SetHighlighted
        // is the same call CombatScreen's arrow keys make.
        var cards = screen.GetNode<Control>("HandArea").GetChildren().OfType<CardView>().ToList();
        if (cards.Count > 0) cards[cards.Count / 2].SetHighlighted(true);
    }

    // The player's status panel, open on the real status cursor. AfterCombatReady
    // already leaves the player holding seven statuses, so this is the existing
    // worst case plus the two debuffs it has no reason to carry - which is what
    // puts both title colours in one shot (StatusRow.IsDebuff picks them) and
    // makes the stack tall enough to be the case HoverTooltip.Balance wraps.
    //
    // Raised through hd_statuses into _UnhandledInput rather than by reaching
    // for the private show method, for the reason ShowNewIntents gives one
    // fixture up: the path a player takes is the path worth shooting. It covers
    // the left of the board on purpose - a reading mode the player toggled, the
    // same trade combatinspect makes with the whole middle.
    private static void ShowStatusPanels(Node screen)
    {
        var combat = CombatManager.Instance;
        if (combat is null) return;

        AfterCombatReady(screen);
        combat.Player.AddStatus(StatusType.Weak, 2);
        combat.Player.AddStatus(StatusType.Vulnerable, 1);
        ((CombatScreen)screen).CallDeferred("Refresh");

        ((CombatScreen)screen)._UnhandledInput(
            new InputEventAction { Action = "hd_statuses", Pressed = true });
    }

    private static void SeedShopRemoval()
    {
        SeedShop();
        // A believable mid-run deck with the two things a player would
        // actually be here to remove: the starters they have outgrown and the
        // Curse an event handed them.
        RunState.Deck = new List<CardDefinition>
        {
            CardDatabase.Get("strike"), CardDatabase.Get("strike"),
            CardDatabase.Get("strike"), CardDatabase.Get("defend"),
            CardDatabase.Get("defend"), CardDatabase.Get("bash"),
            CardDatabase.Get("pain"), CardDatabase.Get("wound"),
        };
    }

    private static void OpenShopRemoval(Node screen) =>
        screen.GetNode<Button>("RemoveCardButton").EmitSignal(BaseButton.SignalName.Pressed);

    private static void SeedMap() => SeedMapWalkedTo(3);

    // Several floors in, not parked on the start node. MapScreen draws four
    // node states and a one-node trail can only show three of them - visited
    // and current were the same button, so ChromeStyles.MapNodeTrailStyle was
    // invisible in every committed shot and a regression in it would have been
    // unreviewable. Walking also puts the untraversed dim next to a real path
    // rather than next to a single lit square, which is the comparison a human
    // is actually checking.
    //
    // Deterministic: always the first successor, so the trail is the same every
    // run like the rest of these fixtures. Two things cut the walk short of
    // `floors`, and both are about what the resulting picture can show:
    //
    //   Boss     - entering one ends the act, so it is a state MapScreen never
    //              renders.
    //   the first "?" it reveals - stopping there is what puts a revealed one
    //              behind the player and, usually, a live one still ahead.
    //              Without it the walk length decides whether the feature is in
    //              the shot at all by coincidence: seed 7's act 1 map once held
    //              exactly two concealed nodes and a 3-floor walk consumed
    //              both, so the map shot a human reaches for first contained
    //              no "?" at all. Deliberately not restated as a count here -
    //              widening the floors to 3-5 regenerated every seed's graph
    //              and would have made any number written down wrong. The rule
    //              is what survives that; the incident is only why it exists.
    private static void SeedMapWalkedTo(int floors)
    {
        RunState.MapNodes = MapGenerator.Generate(new Random(7), RunState.CurrentAct);
        var node = RunState.MapNodes.First(n => n.Floor == 0);
        RunState.VisitedNodeIds = new HashSet<string> { node.Id };
        node.Concealed = false;
        for (int i = 0; i < floors; i++)
        {
            var next = node.NextNodeIds.Select(RunState.GetMapNode).FirstOrDefault();
            if (next is null || next.Type == MapNodeType.Boss) break;
            node = next;
            RunState.VisitedNodeIds.Add(node.Id);

            // Walking a node is what reveals it (MapScreen.EnterNode), so a
            // trail that only set VisitedNodeIds would leave a "?" sitting
            // under the current-node ring - a state no real run reaches, in
            // the one image a human checks this screen against.
            bool wasConcealed = node.Concealed;
            node.Concealed = false;
            if (wasConcealed) break;
        }
        RunState.CurrentNodeId = node.Id;
    }

    // Deep into a run rather than the start of one: a later act, and the
    // HP/max-HP and gold a run that had already cleared the acts before it
    // would plausibly have (RunState.AdvanceAct grants +8 max HP per act).
    private static void SeedActProgress(int actIndex)
    {
        RunState.ActIndex = actIndex;
        RunState.PlayerMaxHp = 50 + 8 * actIndex;
        RunState.PlayerCurrentHp = RunState.PlayerMaxHp - 19;
        RunState.Gold = 180 + 66 * actIndex;
    }

    // Thirteen relics, which is three rows of the six-wide grid and a
    // believable act-3 haul out of the 27 that exist. Two rows is already
    // enough to reach the nodes; a third is what proves the band top tracks the
    // block rather than having been nudged down by one row's worth.
    //
    // Taken in file order rather than named the way SeedCrowdedCombat names
    // its eight, because what this fixture is about is the *count*: the icons
    // themselves get looked at in that shot, at the same 1x, already.
    // No potions seeded alongside: ScreenChrome's block is HP, gold and relics
    // only, so out of combat a potion is not drawn at all and seeding some here
    // would suggest this shot covers something it does not.
    private static void SeedCrowdedMap()
    {
        SeedActMap(2);
        RunState.Relics = RelicDatabase.All.Take(13).Select(r => new RelicInstance(r)).ToList();
    }

    private static void SeedActMap(int actIndex)
    {
        SeedActProgress(actIndex);
        // Deeper than act 1's shot: these acts are longer, and SeedActProgress
        // already says "a run that has cleared what came before".
        SeedMapWalkedTo(4);
    }

    private static void SeedActBossCombat(int actIndex)
    {
        SeedActProgress(actIndex);
        CombatContext.EnemyDefinitionIds = new List<string> { RunState.CurrentAct.BossIds[0] };
        CombatContext.IsElite = false;
        CombatContext.IsBoss = true;
        CombatContext.GoldReward = RunState.CurrentAct.BossGold;
    }

    private static void SeedRest() => RunState.PlayerCurrentHp = 21;

    // Seven un-upgraded cards: two more than the picker's five columns, so the
    // shot shows the wrap rather than a single tidy row.
    private static void SeedRestUpgrade()
    {
        SeedRest();
        RunState.Deck = CardDatabase.All.Take(7).ToList();
    }

    private static void OpenRestUpgrade(Node screen) =>
        screen.GetNode<Button>("CenterContainer/VBoxContainer/ChoiceColumn/SmithButton")
            .EmitSignal(Button.SignalName.Pressed);

    private static void OpenLibraryRelics(Node screen) =>
        screen.GetNode<Button>("Content/CategoryRow/Relics").EmitSignal(Button.SignalName.Pressed);

    private static void OpenLibraryInspectCard(Node screen)
    {
        var grid = screen.GetNode<GridContainer>("Content/CardsPane/Center/CardsGrid");
        var view = grid.GetChild(0).GetChild<CardView>(0);
        view._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false });
    }

    private static void OpenLibraryInspectRelic(Node screen)
    {
        OpenLibraryRelics(screen);
        var tile = screen.GetNode<GridContainer>("Content/RelicsPane/Center/RelicsGrid").GetChild<ActivatablePanel>(0);
        tile._GuiInput(new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false });
    }

    private static void SeedTreasure() => RunState.Relics = new List<RelicInstance>();

    private static void SeedEvent() { }

    // The card-picker half of EventScreen, the same idea `restupgrade` covers
    // for the rest site. Seven cards so the grid wraps to a second row rather
    // than showing one tidy line - wrapping is where a picker's layout breaks
    // first, which is exactly the lesson `restupgrade` was added for.
    //
    // EventScreen rolls its own event off RngStreams.Shop with no way to
    // inject one, and the harness's own FixtureSeed happens to land on an
    // event with no picker - so this searches for a seed that does land on
    // one, then re-seeds to it. A search rather than a magic number because
    // authoring one more event shifts every index, and a hardcoded seed would
    // start quietly shooting the wrong screen instead of failing.
    private static void SeedEventPicker()
    {
        RunState.Deck = CardDatabase.All.Take(7).ToList();
        RunState.Gold = 129;

        var events = EventDatabase.All.ToList();
        for (int seed = 0; seed < 500; seed++)
        {
            RngStreams.Init(seed);
            var rolled = events[RngStreams.Shop.Next(events.Count)];
            if (rolled.Choices.Any(c => c.Specs.Any(s => EventOutcomeRegistry.PickerFor(s) is not null)))
            {
                RngStreams.Init(seed); // Rewind the draw the check just consumed.
                return;
            }
        }

        GD.PrintErr("ScreenShot: no seed in 500 rolled an event with a card picker.");
    }

    // EventScreen rolls its own event in _Ready and takes no injected one, so
    // this presses whichever choice on the rolled event carries a picker. If
    // the seeded RNG rolls an event with none, nothing is pressed and the shot
    // is just the plain event screen - which is why the fixture prints rather
    // than failing silently.
    private static void OpenEventPicker(Node screen)
    {
        var title = screen.GetNode<Label>("CenterContainer/VBoxContainer/TitleLabel").Text;
        var definition = EventDatabase.All.FirstOrDefault(e => e.Title == title);
        int index = definition?.Choices.FindIndex(
            c => c.Specs.Any(s => EventOutcomeRegistry.PickerFor(s) is not null)) ?? -1;

        if (index < 0)
        {
            GD.Print($"ScreenShot: '{title}' has no picker choice; shooting the plain event instead.");
            return;
        }

        screen.GetNode<VBoxContainer>("CenterContainer/VBoxContainer/ChoicesList")
            .GetChild<Button>(index).EmitSignal(Button.SignalName.Pressed);
    }

    private static void SeedUnlocks() { }

    private static void SeedRunEnd()
    {
        RunEndContext.Outcome = RunEndOutcome.Win;
        RunState.Gold = 260;
        RunState.Stats = new RunStats
        {
            MaxFloorReached = 12,
            EnemiesSlain = 18,
            ElitesSlain = 2,
            BossesSlain = 1,
            PerfectElites = 1,
            EventRoomsVisited = 5,
            ComboEarned = true,
        };
    }

    private static string BackupPath(string path) => path + ".shotbak";

    // Puts the meta save back to what the session started with and re-reads it,
    // so a fixture that wrote one cannot bleed into the next screen. Both
    // halves are needed: the manager holds its data in memory, so restoring the
    // file without the reload changes nothing this frame, and reloading without
    // restoring re-reads the fixture's own file.
    private static void RestoreMetaSaveFromBackup()
    {
        const string path = "user://meta_progression.json";
        var backup = BackupPath(path);

        if (FileAccess.FileExists(backup)) Copy(backup, path);
        else if (FileAccess.FileExists(path)) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));

        MetaProgressionManager.Instance.LoadFrom(path);
    }

    private static void BackupSaves()
    {
        foreach (var path in ProtectedSaves)
        {
            if (!FileAccess.FileExists(path)) continue;
            Copy(path, BackupPath(path));
        }
    }

    // Restores each protected save to exactly what it was, including the
    // "didn't exist" case - a screen that CREATES a save the player didn't
    // have must not leave it behind either.
    private static void RestoreSaves()
    {
        foreach (var path in ProtectedSaves)
        {
            var backup = BackupPath(path);
            if (FileAccess.FileExists(backup))
            {
                Copy(backup, path);
                DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(backup));
            }
            else if (FileAccess.FileExists(path))
            {
                DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));
            }
        }
    }

    private static void Copy(string from, string to)
    {
        using var source = FileAccess.Open(from, FileAccess.ModeFlags.Read);
        var bytes = source.GetBuffer((long)source.GetLength());
        using var destination = FileAccess.Open(to, FileAccess.ModeFlags.Write);
        destination.StoreBuffer(bytes);
    }
}
