using Dgm;
using UnityEngine;

namespace DgmCustomCourses;

// A fresh round leaves the player's VISIBLE facing 180 degrees from the basket on the start
// hole (2026-12-19 report), while the game's internal aim is on the basket: throws fly at the
// basket and the aim readout says ~0 degrees. Moving the player transform is trampled by the
// game's own rotation authority, and turning the pad's transform changes nothing visible - so
// the facing must be asserted through the game's own rotation channels once the hole has
// finished loading (ReadyToThrow). Here it lands, the aim holder follows, and the character
// rotation offset is reported for diagnosis.
internal static class ImportedSpawnAim
{
    private static PlayerBehaviour _player;
    private static int _aimedHoleNr = -1;
    private static bool _armed;

    // Armed only once the imported holes are placed: before placement the baskets still sit at
    // their base-course spots, and aiming there would burn the once-per-hole flag on a lie.
    public static void Arm(PlayerBehaviour player)
    {
        _player = player;
        _aimedHoleNr = -1;
        _armed = true;
    }

    public static void Reset()
    {
        _player = null;
        _aimedHoleNr = -1;
        _armed = false;
    }

    public static void Tick()
    {
        // Only rounds whose imported holes were placed get this; a vanilla round never arms it.
        // Unity's null is enough to disarm: the armed player belongs to a round that is gone
        // once its object is destroyed, and statics must never hold dead Unity objects here.
        if (!_armed || _player == null)
        {
            Reset();
            return;
        }
        var round = RoundManager.currentRound;
        var hole = round == null ? null : round.GetCurrentHole();
        if (hole == null || _aimedHoleNr == hole.HoleNr)
            return;
        if (_player.playerState != PlayerState.ReadyToThrow)
            return;
        var basket = hole.ActiveBasket;
        if (basket == null)
            return;
        var dir = basket.transform.position - _player.transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude <= 0.01f)
            return;

        var rot = Quaternion.LookRotation(dir.normalized, Vector3.up);
        // The aim holder is the game's facing authority: the camera and the character follow it,
        // and a bare transform write gets trampled. SetAimHolderRotation is the game's own door.
        UnityMember.Call(_player, "SetAimHolderRotation", dir.normalized);
        var holder = _player.GetAimHolder();
        if (holder != null)
            holder.rotation = rot;
        _player.transform.rotation = rot;
        _aimedHoleNr = hole.HoleNr;
        Plugin.LogSource.LogInfo($"Imported spawn aim: hole {hole.HoleNr} turned to its basket ({basket.transform.position}): bodyYaw={_player.transform.eulerAngles.y:F1}, holderYaw={(holder != null ? holder.eulerAngles.y : float.NaN):F1}.");
    }
}
