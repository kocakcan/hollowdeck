using Godot;
using Hollowdeck.Run;

namespace Hollowdeck.UI;

public partial class SettingsScreen : Control
{
    public override void _Ready()
    {
        ScreenBackground.AttachMenu(this);
        var volumeSlider = GetNode<HSlider>("CenterContainer/VBoxContainer/VolumeSlider");
        volumeSlider.Value = SettingsManager.Instance.MasterVolume;
        volumeSlider.ValueChanged += v => SettingsManager.Instance.SetMasterVolume((float)v);

        var musicVolumeSlider = GetNode<HSlider>("CenterContainer/VBoxContainer/MusicVolumeSlider");
        musicVolumeSlider.Value = SettingsManager.Instance.MusicVolume;
        musicVolumeSlider.ValueChanged += v => SettingsManager.Instance.SetMusicVolume((float)v);

        var sfxVolumeSlider = GetNode<HSlider>("CenterContainer/VBoxContainer/SfxVolumeSlider");
        sfxVolumeSlider.Value = SettingsManager.Instance.SfxVolume;
        sfxVolumeSlider.ValueChanged += v => SettingsManager.Instance.SetSfxVolume((float)v);

        // The one row with a numeric readout, and the reason is that this
        // setting has no immediate feedback where the three above it do. A
        // volume slider is audible the instant it moves; a Tween bakes its
        // duration when it is *created*, so this screen's own drifting haze
        // keeps its old period until something rebuilds it. The frame steppers
        // do follow immediately, which makes the feedback partial rather than
        // absent - and partial feedback on an unlabelled 0.5-to-2.0 slider is
        // worse than none.
        //
        // Range assigned from SettingsManager's constants rather than trusted
        // from the scene: the getter clamps to them, so a slider authored wider
        // would offer a value the setting silently refuses.
        var animationSpeedSlider = GetNode<HSlider>("CenterContainer/VBoxContainer/AnimationSpeedSlider");
        var animationSpeedLabel = GetNode<Label>("CenterContainer/VBoxContainer/AnimationSpeedLabel");
        animationSpeedSlider.MinValue = SettingsManager.MinAnimationSpeed;
        animationSpeedSlider.MaxValue = SettingsManager.MaxAnimationSpeed;
        animationSpeedSlider.Value = SettingsManager.Instance.AnimationSpeed;
        animationSpeedLabel.Text = AnimationSpeedText(SettingsManager.Instance.AnimationSpeed);
        animationSpeedSlider.ValueChanged += v =>
        {
            SettingsManager.Instance.SetAnimationSpeed((float)v);
            animationSpeedLabel.Text = AnimationSpeedText((float)v);
        };

        // Seeded from the live window mode rather than the saved flag: the OS
        // can put the game fullscreen without this setting ever being touched
        // (macOS green button), and a checkbox reading "off" on a fullscreen
        // game needs two clicks to turn it off. Assigned before Toggled is
        // subscribed, so seeding fires nothing.
        var fullscreenToggle = GetNode<CheckButton>("CenterContainer/VBoxContainer/FullscreenToggle");
        fullscreenToggle.ButtonPressed = SettingsManager.Instance.WindowIsFullscreen;
        fullscreenToggle.Toggled += pressed => SettingsManager.Instance.SetFullscreen(pressed);

        var reduceMotionToggle = GetNode<CheckButton>("CenterContainer/VBoxContainer/ReduceMotionToggle");
        reduceMotionToggle.ButtonPressed = SettingsManager.Instance.ReduceMotion;
        reduceMotionToggle.Toggled += pressed => SettingsManager.Instance.SetReduceMotion(pressed);

        foreach (var slider in new[] { volumeSlider, musicVolumeSlider, sfxVolumeSlider, animationSpeedSlider })
        {
            ChromeStyles.ApplyFocusableSliderStyle(slider);
        }

        var backButton = GetNode<Button>("CenterContainer/VBoxContainer/BackButton");
        backButton.Pressed += () => AudioManager.Instance?.PlaySfx("ui_click");
        backButton.Pressed += OnBackPressed;

        // Focus starts on the first slider, and Escape leaves - this screen
        // had no keyboard exit at all. Note HSlider eats Left/Right to change
        // its value, so moving *between* rows here is Up/Down (or Tab), which
        // is Godot's default behaviour and the reason nothing here overrides
        // the arrow keys.
        ScreenKeyboardNav.Attach(this, () => volumeSlider, OnBackPressed);
    }

    // Public so ScreenSmokeTest reads the label back through the same formatter
    // that wrote it, rather than restating "1.25x" as a literal beside it.
    public static string AnimationSpeedText(float speed) => $"Animation Speed - {speed:0.##}x";

    private void OnBackPressed() => RunManager.Instance.ChangeScreen(RunManager.ScreenState.MainMenu);
}
