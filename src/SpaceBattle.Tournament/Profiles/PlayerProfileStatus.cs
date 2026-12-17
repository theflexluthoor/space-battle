namespace SpaceBattle.Tournament.Profiles;

/// <summary>
/// Lifecycle status of a <see cref="PlayerProfile"/> aggregate (Flow 5.3).
/// </summary>
public enum PlayerProfileStatus
{
    Active = 1,
    DeactivationRequested = 2,
    Deactivated = 3,
}
