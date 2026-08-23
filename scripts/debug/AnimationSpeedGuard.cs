using System;
using Hollowdeck.Run;

namespace Hollowdeck.Debug;

// Pins the animation-speed setting to 1x for the duration of a test.
//
// The same seam HardCutGuard exists for, one setting over: SettingsManager
// loads the *developer's* user://settings.json, and Motion.Seconds divides
// every animated period in the game by what it finds there. Several suites
// drive a frame stepper against a fixed tick budget, so without this they pass
// or fail on a file that has nothing to do with the test.
//
// It is load-bearing rather than defensive, and the measurement is worth
// keeping: PixelSpecSmokeTest.TestACombatEffectAdvancesAndFrees ticks a
// four-frame Impact burst for BurstBudgetTicks = 30 frames of 1/60s and then
// asserts the rect freed *itself*. At CombatFx.FrameSeconds = 0.06 the run is
// ~15 ticks; at 0.5x it is ~29, inside the budget by a single frame, and any
// slower is red. A developer who had turned the slider down would have seen
// that suite fail on a branch that did not touch it.
//
//     using (AnimationSpeedGuard.Protect())
//     {
//         // ...test that drives _Process or waits on wall clock...
//     }
//
// Writes to a scratch path, never user://settings.json, and restores the real
// file's value on Dispose - so running the suite can never change what the
// player sees next launch.
public readonly struct AnimationSpeedGuard : IDisposable
{
    private const string ScratchPath = "user://animspeed_settings_test.json";

    private readonly float _wasSpeed;

    private AnimationSpeedGuard(float wasSpeed) => _wasSpeed = wasSpeed;

    public static AnimationSpeedGuard Protect()
    {
        var settings = SettingsManager.Instance;
        float previous = settings.AnimationSpeed;
        settings.SetAnimationSpeed(1f, ScratchPath);
        return new AnimationSpeedGuard(previous);
    }

    public void Dispose() => SettingsManager.Instance.SetAnimationSpeed(_wasSpeed, ScratchPath);
}
