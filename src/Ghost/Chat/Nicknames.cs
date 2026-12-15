using System.Security.Cryptography;

namespace Ghost.Chat;

public static class Nicknames
{
    private static readonly string[] Adjectives =
    [
        "Quiet", "Pale", "Silent", "Misty", "Hollow", "Faint", "Drifting", "Lunar",
        "Velvet", "Ashen", "Hidden", "Wandering", "Dim", "Frosty", "Sleepy", "Distant",
    ];

    private static readonly string[] Nouns =
    [
        "Fox", "Owl", "Moth", "Lantern", "Raven", "Comet", "Shade", "Echo",
        "Willow", "Ember", "Harbor", "Otter", "Heron", "Lynx", "Fern", "Tide",
    ];

    public static string Random() =>
        $"{Adjectives[RandomNumberGenerator.GetInt32(Adjectives.Length)]} {Nouns[RandomNumberGenerator.GetInt32(Nouns.Length)]}";
}
