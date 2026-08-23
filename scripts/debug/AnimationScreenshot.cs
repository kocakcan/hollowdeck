using System.Collections.Generic;
using System.Linq;
using Godot;
using Hollowdeck.Combat;
using Hollowdeck.Data;
using Hollowdeck.Run;
using Hollowdeck.UI;

namespace Hollowdeck.Debug;

// Visual check for Phase 3 combat feel (hit-stop, damage-scaled shake,
// ghost HP bar, crit floating text, turn banner): unlike ArtScreenshot
// (static, at-rest), this drives real gameplay actions and screenshots
// mid-animation, since none of Phase 3's additions are visible in a static
// snapshot. Run windowed (not --headless, same GetViewport().GetTexture()
// constraint ArtScreenshot/StyleReferenceScreen document):
// `godot --path . scenes/debug/AnimationScreenshot.tscn`.
public partial class AnimationScreenshot : Node
{
    public override async void _Ready()
    {
        CardDatabase.LoadAll();
        EnemyDatabase.LoadAll();
        ActDatabase.LoadAll();
        AscensionDatabase.LoadAll();
        RelicDatabase.LoadAll();
        PotionDatabase.LoadAll();

        RunState.PlayerMaxHp = 70;
        RunState.PlayerCurrentHp = 70;
        // A big Strike-only deck so the opening hand is guaranteed a lethal-
        // looking multi-hit big hit against a low-HP target, reliably
        // crossing the bigHit threshold (>= max(10, MaxHp*0.2)) for the
        // crit-text/hit-stop/shake path instead of leaving it to chance.
        RunState.Deck = Enumerable.Repeat(CardDatabase.Get("bash"), 10).ToList();
        RunState.Relics = new List<RelicInstance>();
        RunState.Potions = new List<PotionInstance>();

        CombatContext.EnemyDefinitionIds = new List<string> { "slime" };
        CombatContext.IsElite = false;
        CombatContext.IsBoss = false;

        var combat = GD.Load<PackedScene>("res://scenes/CombatScreen.tscn").Instantiate();
        AddChild(combat);
        var manager = Hollowdeck.Combat.CombatManager.Instance!;

        for (int i = 0; i < 15; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await Snapshot("user://anim_00_turn_banner.png");

        // Play the first playable card at the enemy - Bash (8 damage) vs a
        // 32-HP slime is >= 20% MaxHp, so this should cross the bigHit
        // threshold and trigger hit-stop + crit-sized floating text + a
        // visibly draining ghost bar.
        var playable = manager.Player.Piles.Hand.FirstOrDefault(c => c.Definition.Cost <= manager.Player.CurrentEnergy);
        if (playable is not null)
        {
            var enemy = manager.Enemies[0];
            manager.TryPlayCard(playable, enemy);
        }

        // ~60ms hit-stop + a few frames into the shake/damage-number punch,
        // before the 0.6s floating text finishes and before the ghost bar's
        // 0.15s hold + drain completes - should land mid-animation for all
        // three at once.
        for (int i = 0; i < 10; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await Snapshot("user://anim_01_hit_reaction.png");

        // Let the ghost bar fully catch up and the floating text finish.
        for (int i = 0; i < 40; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await Snapshot("user://anim_02_settled.png");

        await SnapshotCombatEffects(combat);

        GetTree().Quit();
    }

    // The four combat effect bursts, one per beat, held still.
    //
    // They cannot be caught by waiting frames the way everything above is. A
    // burst is 4 x CombatFx.FrameSeconds = 0.24s, and this scene does enough
    // real work per frame that a frame-counted wait is not a reliable clock -
    // shooting 10 frames after the card resolved caught the beat *after* the
    // burst had already finished and freed itself, with the effect working
    // perfectly. A shot that only sometimes contains its subject is worse than
    // no shot, because a green-looking one proves nothing.
    //
    // So this drives the animators directly instead: spawn four bursts across
    // the board and tick the i-th one i times, which puts flash / ring / arms /
    // motes on screen at once, deterministically, over the real backdrop at the
    // real 5x. That is the only view in the project of what these look like in
    // place rather than as files - `artgen validate` reads pixels, the Rust
    // tests read shape, and PixelSpecSmokeTest reads the driver. None of them
    // can see whether a burst reads.
    private async System.Threading.Tasks.Task SnapshotCombatEffects(Node combat)
    {
        // Reduce Motion is pinned off, through a scratch settings path so the
        // real file is untouched - the same trick PixelSpecSmokeTest uses. It
        // matters here because that setting *declines the opening flash frame*,
        // so with it on the sheet silently starts a beat late and the fourth
        // burst has already freed itself by the time the shot is taken. This
        // shot's job is to show the full-strength effect; the declined variant
        // is asserted rather than photographed.
        // The animation speed is pinned for the same reason and against the same
        // scratch path, and it is the sharper of the two: the loop below advances
        // a burst by calling _Process once at exactly CombatFx.FrameSeconds, and
        // Motion.Seconds divides the animator's cadence by the setting. Measured
        // at 0.5x that call is half a frame long and advances nothing, so all four
        // bursts photograph on frame 0 - a staircase sheet that renders as a row
        // of identical discs, with nothing failing anywhere.
        bool reduceMotion = SettingsManager.Instance.ReduceMotion;
        float animationSpeed = SettingsManager.Instance.AnimationSpeed;
        const string scratch = "user://settings_animshot.json";
        SettingsManager.Instance.SetReduceMotion(false, scratch);
        SettingsManager.Instance.SetAnimationSpeed(1f, scratch);

        // Placed either side of the enemy column (roughly x 500-660) and in the
        // band between the enemy row and the top of the fan, so the bursts sit
        // over the backdrop rather than over the furniture they would obscure.
        var beats = new[] { CombatFx.Impact, CombatFx.Ward, CombatFx.Bloom, CombatFx.Venom };
        var spots = new[] { new Vector2(280, 270), new Vector2(470, 270),
                            new Vector2(760, 270), new Vector2(950, 270) };

        for (int i = 0; i < beats.Length; i++)
        {
            CombatFx.Play(combat, spots[i], beats[i]);

            // The last-spawned rect is the one just added, and its animator is
            // its only SpriteAnimator child.
            var rect = combat.GetChildren().OfType<TextureRect>().LastOrDefault();
            var animator = rect?.GetChildren().OfType<SpriteAnimator>().FirstOrDefault();
            for (int frame = 0; frame < i; frame++) animator?._Process(CombatFx.FrameSeconds);

            // Then stop the driver, because Snapshot awaits a ProcessFrame and
            // the engine would tick every one of these again on the way to it.
            // Without this the shot is off by one beat and the last burst has
            // already freed itself - which is what the first version did, and
            // it looked plausible enough to keep.
            animator?.SetProcess(false);
        }

        await Snapshot("user://anim_03_combat_effects.png");

        foreach (var stale in combat.GetChildren().OfType<TextureRect>().Where(r => r.GetChildren().OfType<SpriteAnimator>().Any()))
        {
            stale.QueueFree();
        }

        await SnapshotTheBladesInFlight(combat);

        SettingsManager.Instance.SetReduceMotion(reduceMotion, scratch);
        SettingsManager.Instance.SetAnimationSpeed(animationSpeed, scratch);
        if (Godot.FileAccess.FileExists(scratch)) DirAccess.RemoveAbsolute(scratch);
    }

    // Both blades, each laid out along the path it actually takes.
    //
    // They are the two effects whose direction comes from *motion* rather than
    // from the art (CombatFx.PlayTravelling), which makes them the two a single
    // still cannot show at all: a frame is a bar on a diagonal, and what the
    // player reads is that bar crossing the board. A tween also cannot be
    // stepped the way _Process can, so waiting for one would be the same
    // unreliable clock the sheet above exists to avoid.
    //
    // So this spawns four travelling runs per blade whose *origins* are the
    // points the real tween passes through, and ticks the i-th to its i-th
    // frame. The lines are live geometry - CombatScreen pins PlayerSprite at
    // canvas (120, 350) and every target is an EnemyView centre inside EnemyRow
    // - so what is photographed is the path the game takes, not an arrangement
    // chosen to look good. Together they are the only view in the project of the
    // thing this feature turns on: one drawn axis, two directions of travel,
    // told apart by pigment alone. fx.rs asserts the shape is shared and the
    // colours are not; nothing but these two frames says whether oxblood reads
    // against the backdrop.
    //
    // One shot each, and they cannot share one. The whole point of the pair is
    // that the two vectors are the same undirected *line*, so laid out together
    // they overlap along their length and collide outright at the player, who
    // is an endpoint of both. Photographed that way the outgoing blade's
    // opening flash sits under the incoming blade's motes, which is a picture
    // of the two runs interfering rather than of either one. Two frames of film
    // cost nothing; a still that has to be explained costs the shot.
    //
    // Different enemy slots, deliberately: the outgoing goes to the middle of
    // the row (about -34 degrees) and the incoming comes from its right-hand end
    // (about 167, i.e. -13 read as a line), which is most of the band the one
    // authored axis has to cover.
    private async System.Threading.Tasks.Task SnapshotTheBladesInFlight(Node combat)
    {
        var player = new Vector2(120, 350);

        LayBladeAlongItsPath(combat, player, new Vector2(576, 170), CombatFx.Swipe);
        KillEveryTween();
        await Snapshot("user://anim_04_swipe_in_flight.png");

        foreach (var stale in combat.GetChildren().OfType<TextureRect>()
                     .Where(r => r.GetChildren().OfType<SpriteAnimator>().Any()))
        {
            stale.QueueFree();
        }
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        LayBladeAlongItsPath(combat, new Vector2(876, 170), player, CombatFx.Gash);
        KillEveryTween();
        await Snapshot("user://anim_05_gash_in_flight.png");

        foreach (var stale in combat.GetChildren().OfType<TextureRect>()
                     .Where(r => r.GetChildren().OfType<SpriteAnimator>().Any()))
        {
            stale.QueueFree();
        }
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        // The one composite this project has that nothing else can show: an
        // incoming blade arriving into the ward burst it is about to be stopped
        // by. It is worth its own frame because it is the only place two runs
        // land on the same point *by design* - every other pairing in the sheet
        // is two effects kept deliberately apart.
        //
        // What it is here to answer is whether oxblood reads against ward's
        // blue at the moment they overlap. They do overlap: the blade lands at
        // half its run (0.08s) and the burst blooms over 0.24s, which is the
        // relation PixelSpecSmokeTest pins - so the blade is still on screen
        // while the ward opens under it, and that is the beat rather than a
        // collision.
        //
        // Unlike every other shot in this file, this one is **not** stepped by
        // hand. Both effects are spawned exactly as a fight spawns them - blade
        // first, because PlayAttackApproach runs before the burst - and then run
        // on the real clock until the ward reaches its ring frame, at which
        // point everything is frozen where it stands.
        //
        // Stepping was tried and photographed the wrong instant twice, which is
        // why it is worth the polling loop, and what it turned up is worth
        // recording because it is not what the beat feels like: **the two runs
        // do not meet in mid-air.** The travel is TravelFraction (0.5) of a
        // four-frame 0.16s run, so 0.08s, and the ward does not open its ring
        // until 0.06s - by which point Motion.Jolt, an ease-out, has carried
        // the blade almost the whole way. So the overlap this shot is here to
        // judge happens *on the player*, in the same pixels, which is exactly
        // why the pair needed a frame of its own and why every other pairing in
        // this sheet is kept apart.
        //
        // Stepped by hand it photographed the landing instead: the blade
        // arrives on its third frame, already breaking into motes, so the still
        // was honest about the arrival and showed none of the blade. Caught in
        // review, by rendering it. This file's rule is that a shot which only
        // sometimes contains its subject is worse than none; one that never
        // does is worse again, because it still looks like evidence.
        //
        // The frozen frame index is exact - the loop polls it - while the blade's
        // position is wherever the real easing has it after a real 0.06s, so it
        // can shift by a frame's travel between runs. That is the same
        // looping-animation wobble ScreenShot's own note declines to chase, and
        // it is preferable to a fraction picked here to look right.
        CombatFx.PlayTravelling(combat, new Vector2(876, 170), player, CombatFx.Gash);
        CombatFx.Play(combat, player, CombatFx.Ward);

        // Polled on the frame index rather than waited out in milliseconds: the
        // whole overlap is 0.06s against a 60fps tick, so a wait long enough to
        // be reliable is longer than the thing being photographed.
        for (int i = 0; i < 30 && !ShowsFrame(combat, CombatFx.Ward, 1); i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        FreezeEveryRun(combat);
        KillEveryTween();
        await Snapshot("user://anim_06_gash_into_ward.png");
    }

    // Whether `effect`'s run is currently showing frame `frame`. Read off the
    // texture rather than off SpriteAnimator's private cursor, which is also
    // what the shot itself is a picture of.
    private static bool ShowsFrame(Node combat, string effect, int frame) =>
        combat.GetChildren().OfType<TextureRect>()
            .Any(r => r.Texture?.ResourcePath.EndsWith($"/{effect}_{frame}.png") == true);

    // Stop every effect driver where it stands, so the engine cannot tick one
    // more time on the way to Snapshot's own awaited frame - the off-by-one beat
    // the sheet above records paying for once already.
    private static void FreezeEveryRun(Node combat)
    {
        foreach (var animator in combat.GetChildren().OfType<TextureRect>()
                     .SelectMany(r => r.GetChildren().OfType<SpriteAnimator>()))
        {
            animator.SetProcess(false);
        }
    }

    // Every live tween, killed before a blade shot. The travel tweens would
    // otherwise carry all four rects to the target and stack them on one point -
    // which is exactly the "it worked perfectly and photographed nothing"
    // failure the sheet above records, arriving through the one channel that
    // sheet does not have. Killing the lot rather than filtering is deliberate:
    // these are the last shots in the run, and an enemy's idle pulse frozen
    // mid-cycle is one less thing making the image non-deterministic.
    private void KillEveryTween()
    {
        foreach (var tween in GetTree().GetProcessedTweens()) tween.Kill();
    }

    // One blade's four frames, stepped along the line it travels.
    private static void LayBladeAlongItsPath(Node combat, Vector2 from, Vector2 to, string blade)
    {
        for (int i = 0; i < 4; i++)
        {
            CombatFx.PlayTravelling(combat, from.Lerp(to, i / 3f), to, blade);

            var rect = combat.GetChildren().OfType<TextureRect>().LastOrDefault();
            var animator = rect?.GetChildren().OfType<SpriteAnimator>().FirstOrDefault();
            for (int frame = 0; frame < i; frame++) animator?._Process(CombatFx.TravelFrameSeconds);
            animator?.SetProcess(false);
        }
    }

    private async System.Threading.Tasks.Task Snapshot(string path)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GetViewport().GetTexture().GetImage().SavePng(path);
        GD.Print($"saved {path}");
    }
}
