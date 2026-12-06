using System.Reflection;

namespace ExileCore.Core;

/// <summary>How a build is distributed. It is chosen when the package is built and cannot be changed by the user.</summary>
public enum DistributionProfile
{
    /// <summary>A developer's own build: every feature, the localization extraction tools.</summary>
    Developer,
    /// <summary>A package for internal verification (may carry the language pack that is not cleared for distribution).</summary>
    InternalTest,
    /// <summary>A public preview release.</summary>
    PublicBeta,
    /// <summary>A public stable release.</summary>
    PublicStable
}

/// <summary>
/// The features that depend on rights and permissions that are not confirmed yet. A public build switches them off:
/// live requests to the trade API of Grinding Gear Games, typing chat commands into the game and the tools that
/// extract game files. The whisper panel (reading Client.txt) is available in every profile; the player controls it with
/// the log toggle. There is no switch for the user: the profile is part of the package.
/// </summary>
public sealed record ReleasePolicy(DistributionProfile Profile)
{
    public const string MetadataKey = "DistributionProfile";

    public bool IsPublic => Profile is DistributionProfile.PublicBeta or DistributionProfile.PublicStable;

    /// <summary>Searches and listing fetches on the official trade API (the official trade site is still opened in the browser).</summary>
    public bool LiveTradeApi => !IsPublic;

    /// <summary>
    /// Typing a trade command into the game window on a button press. A public build only copies the command and the player sends
    /// it, until Grinding Gear Games confirms that typing it is acceptable (owner's decision of 2026-12-03).
    /// </summary>
    public bool ChatTyping => !IsPublic;

    /// <summary>Building a language pack from an installed game: a developer's operation, never an end user's.</summary>
    public bool LanguagePackBuilder => Profile == DistributionProfile.Developer;

    /// <summary>A public build carries the Russian game texts only when their distribution has been cleared.</summary>
    public bool RequiresClearedLanguagePack => IsPublic;

    private static ReleasePolicy? _current;

    public static ReleasePolicy Current => _current ??= FromAssembly(Assembly.GetEntryAssembly());

    /// <summary>For tests: replaces the policy (null restores the one read from the program).</summary>
    public static void Override(ReleasePolicy? policy) => _current = policy;

    public static ReleasePolicy FromAssembly(Assembly? assembly)
    {
        var value = assembly?.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == MetadataKey)?.Value;
        return new ReleasePolicy(Enum.TryParse<DistributionProfile>(value, ignoreCase: true, out var profile) ? profile : DistributionProfile.Developer);
    }
}
