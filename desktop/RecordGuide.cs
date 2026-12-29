namespace Lacr;

// These public desktop pages contain the publisher's scan instructions.
// They are not a login flow and must never be sent a UID or a session URL.
internal static class RecordGuide
{
    internal static string? Address(string game) => game switch
    {
        "hk4e"  => "https://webstatic.mihoyo.com/app/community-game-records/?game_id=2",
        "hkrpg" => "https://webstatic.mihoyo.com/app/community-game-records/rpg/index.html?game_id=6",
        "nap"   => "https://act.mihoyo.com/app/mihoyo-zzz-game-record/m.html?mhy_presentation_style=fullscreen#/zzz/landing",
        _ => null
    };
}
