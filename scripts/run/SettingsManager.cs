using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace Hollowdeck.Run;

// Autoload singleton for OS/hardware-scoped settings (volume, window mode) -
// kept separate from MetaProgressionManager since it's not save-progress
// data, same reasoning as MetaProgressionManager being separate from
// RunState. Same FileAccess+System.Text.Json persistence idiom, same
// path-parameterized LoadFrom/SaveTo testability seam.
public partial class SettingsManager : Node
{
    public static SettingsManager Instance { get; private set; } = null!;

    private const string SavePath = "user://settings.json";

    // The animation-speed dial's range, public because SettingsScreen builds
    // its slider from it and AudioSmokeTest asserts the clamp against it -
    // three copies of 0.5 and 2.0 is three places for the slider to offer a
    // value the getter then quietly refuses.
    //
    // The floor is load-bearing beyond taste: Motion.Seconds *divides* by this,
    // so a positive minimum is what makes the divide-by-zero arm unwritable
    // rather than merely unwritten.
    public const float MinAnimationSpeed = 0.5f;
    public const float MaxAnimationSpeed = 2f;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private SettingsData _data = new();

    public float MasterVolume => _data.MasterVolume;
    public float MusicVolume => _data.MusicVolume;
    public float SfxVolume => _data.SfxVolume;
    public bool Fullscreen => _data.Fullscreen;
    public bool ReduceMotion => _data.ReduceMotion;

    // Clamped on the *getter*, not only in the setter below, and the difference
    // is a real failure rather than belt-and-braces: LoadFrom deserializes
    // straight into _data and bypasses every setter, so a hand-edited or
    // truncated `"AnimationSpeed": 0` would reach Motion.Seconds as a division
    // by zero and freeze every animation in the game with nothing thrown. Same
    // argument as CardPool.WeightOf clamping rather than trusting its caller,
    // for the same reason: the number arrives from a save file.
    public float AnimationSpeed =>
        Math.Clamp(_data.AnimationSpeed, MinAnimationSpeed, MaxAnimationSpeed);

    // What the window is doing *right now*, which is not the same question as
    // what _data.Fullscreen remembers: the player can go fullscreen with the OS
    // (the macOS green button, Cmd+Ctrl+F) without ever touching the toggle.
    // SettingsScreen seeds its checkbox from this, so the control states the
    // truth and switching it off works from either route.
    public bool WindowIsFullscreen =>
        DisplayServer.WindowGetMode() is DisplayServer.WindowMode.Fullscreen
            or DisplayServer.WindowMode.ExclusiveFullscreen;

    // Bumped by ApplyWindow, read by AudioSmokeTest. A headless DisplayServer
    // reports Windowed whatever it is told, so "the window mode did not change"
    // is a check that cannot fail there; counting the calls is the same
    // assertion in a form that can.
    internal static int WindowModeApplications;

    public override void _Ready()
    {
        Instance = this;
        LoadFrom(SavePath);
        ApplyAudio();
        ApplyWindow();
    }

    public void SetMasterVolume(float linear, string? path = null)
    {
        _data.MasterVolume = Math.Clamp(linear, 0f, 1f);
        ApplyAudio();
        SaveTo(path ?? SavePath);
    }

    public void SetMusicVolume(float linear, string? path = null)
    {
        _data.MusicVolume = Math.Clamp(linear, 0f, 1f);
        ApplyAudio();
        SaveTo(path ?? SavePath);
    }

    public void SetSfxVolume(float linear, string? path = null)
    {
        _data.SfxVolume = Math.Clamp(linear, 0f, 1f);
        ApplyAudio();
        SaveTo(path ?? SavePath);
    }

    public void SetFullscreen(bool fullscreen, string? path = null)
    {
        _data.Fullscreen = fullscreen;
        ApplyWindow();
        SaveTo(path ?? SavePath);
    }

    public void SetReduceMotion(bool reduceMotion, string? path = null)
    {
        _data.ReduceMotion = reduceMotion;
        SaveTo(path ?? SavePath);
    }

    // No Apply step, like SetReduceMotion above: the value is read live at each
    // site (through Motion.Seconds) rather than pushed into a subsystem, so
    // there is nothing to re-assert. The clamp here is the ordinary one; the
    // one that matters is on the getter.
    public void SetAnimationSpeed(float speed, string? path = null)
    {
        _data.AnimationSpeed = Math.Clamp(speed, MinAnimationSpeed, MaxAnimationSpeed);
        SaveTo(path ?? SavePath);
    }

    // Two applies, not one, and the split is the whole point: these used to be
    // a single Apply() that every setter called, so nudging a volume slider
    // re-asserted the *saved* window mode. A player who had gone fullscreen
    // through the OS had never set that flag, so changing the volume threw them
    // back into a window. A setting only touches the subsystem it names.
    private void ApplyAudio()
    {
        ApplyBusVolume("Master", _data.MasterVolume);
        ApplyBusVolume("Music", _data.MusicVolume);
        ApplyBusVolume("SFX", _data.SfxVolume);
    }

    private void ApplyWindow()
    {
        WindowModeApplications++;
        DisplayServer.WindowSetMode(_data.Fullscreen
            ? DisplayServer.WindowMode.Fullscreen
            : DisplayServer.WindowMode.Windowed);
    }

    // Guarded on GetBusIndex != -1 since "Music"/"SFX" are created at
    // runtime by AudioManager, not authored in a bus layout resource -
    // this keeps Apply() safe even if autoload order is ever changed.
    private static void ApplyBusVolume(string busName, float linear)
    {
        int idx = AudioServer.GetBusIndex(busName);
        if (idx == -1) return;
        bool muted = linear <= 0.0001f;
        AudioServer.SetBusMute(idx, muted);
        if (!muted) AudioServer.SetBusVolumeDb(idx, Mathf.LinearToDb(linear));
    }

    public void LoadFrom(string path)
    {
        if (!FileAccess.FileExists(path))
        {
            _data = new SettingsData();
            return;
        }

        try
        {
            using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            _data = JsonSerializer.Deserialize<SettingsData>(file.GetAsText(), Options) ?? new SettingsData();
        }
        catch (Exception e)
        {
            GD.PushWarning($"SettingsManager: '{path}' unreadable ({e.Message}); using defaults.");
            _data = new SettingsData();
        }
    }

    public void SaveTo(string path)
    {
        using var file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
        file.StoreString(JsonSerializer.Serialize(_data, Options));
    }
}
