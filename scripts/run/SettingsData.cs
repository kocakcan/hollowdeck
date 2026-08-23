namespace Hollowdeck.Run;

public class SettingsData
{
    public int SaveVersion { get; set; } = 1;
    public float MasterVolume { get; set; } = 1f;
    public float MusicVolume { get; set; } = 1f;
    public float SfxVolume { get; set; } = 1f;
    public bool Fullscreen { get; set; } = false;
    public bool ReduceMotion { get; set; } = false;

    // No SaveVersion bump for this one, and that is the same argument the run
    // save makes at v3/v4/v5: an older settings.json has no key, so the
    // property initializer stands - and 1x is exactly the speed that file in
    // fact played at. Absent is already the right reading.
    public float AnimationSpeed { get; set; } = 1f;
}
