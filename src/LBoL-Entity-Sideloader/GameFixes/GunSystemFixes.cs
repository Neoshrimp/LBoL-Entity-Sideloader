using HarmonyLib;
using LBoL.Presentation.Bullet;
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace LBoLEntitySideloader.GameFixes
{
    /// <summary>
    /// ===========================
    /// Bounce/Reflection event fix
    /// ===========================
    /// <br></br>
    /// Bug: The game's check for the reflection events (type 9 and 10) triggering is purely positional ("is this bullet above y = 4.5?")
    /// That means when the bullet reaches the border, it will flip, then it will see that it's still above the border, then it will flip again.
    /// Continuing to do so until all reflection charges have been used.
    /// 
    /// Fix:
    /// The check is buried within the giant Projectile.Tick().
    /// So instead of rewriting the entire thing, we just hide the position from tick, then restore it at the end of the function.
    /// 
    /// Prefix : if the bullet is past a wall but NOT heading out through it, temporarily
    ///          set the position of that x or y as 0 so the original positional test fails.
    /// Postfix: restore the real position.
    /// 
    /// Handles per axis, so it still reflected correctly in corners (using up two charges).
    /// </summary>
    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Tick))]
    public static class BounceEventFix
    {
        private const float BoundY = 4.5f;
        private const float BoundX = 8f;

        private static bool HasBouncingEvent(Projectile p)
        {
            List<BulletEvent> events = p.BulletEvents;
            if (events == null)
            {
                return false;
            }

            for (int i = 0; i < events.Count; i++)
            {
                BulletEvent be = events[i];
                int type = be.EventType[0];

                // Is this event a reflection event, has it started yet, and does it have charges?
                if ((type == 9 || type == 10) && p.LifeTick >= be.EventStart && be.Delta >= 0f)
                {
                    return true;
                }
            }

            return false;
        }

        [HarmonyPrefix]
        private static void Prefix(Projectile __instance, out Vector3? __state)
        {
            __state = null;
            // FirstTickFlag: FirstTick() takes Position from transform.localPosition, so the transform must not be touched on a bullet's first tick. (Events don't run on that tick anyway, and Velocity is stale from the pool until FirstTick sets it.)
            if (!(__instance is Bullet) || !__instance.Active || __instance.FirstTickFlag
                || !__instance.EventExist || !HasBouncingEvent(__instance))
            {
                return;
            }

            Vector3 pos = __instance.transform.position;
            Vector3 vel = __instance.Velocity;
            float x = pos.x;
            float y = pos.y;

            // Past the wall but moving along/away from it (pos * vel <= 0) -> not a bounce.
            if (Mathf.Abs(y) > BoundY && y * vel.y <= 0f)
            {
                y = 0f;
            }

            if (Mathf.Abs(x) > BoundX && x * vel.x <= 0f)
            {
                x = 0f;
            }

            if (x == pos.x && y == pos.y)
            {
                return;
            }

            __state = pos;
            __instance.transform.position = new Vector3(x, y, pos.z);
        }

        [HarmonyPostfix]
        private static void Postfix(Projectile __instance, Vector3? __state)
        {
            Vector3? saved = __state;
            if (saved.HasValue && __instance)
            {
                __instance.transform.position = saved.Value;
            }
        }
    }

    /// <summary>
    /// ===================
    /// Nested Children Fix
    /// ===================
    /// <br></br>
    /// Bug: 
    /// ShootType 2 pieces whose parent is itself a child (Type 2 or Type 3) are never spawned. 
    /// Child launchers are stored in `gun.ChildLaunchers` instead of `gun.Launchers`, and the 
    /// game only ever checks `gun.Launchers` for children.
    /// 
    /// Type 3 "DeathRattle" pieces already work under child pieces.
    /// 
    /// Fix:
    /// Whenever any child launcher is created, we check if its piece has its own Type-2 
    /// children and recursively create launchers for them. 
    /// CalcLauncher automatically adds them to `gun.ChildLaunchers`, where the game will 
    /// queue and fire them normally.
    /// </summary>
    [HarmonyPatch(typeof(GunManager), nameof(GunManager.CalcLauncher))]
    public static class NestedType2Children
    {
        private const int MaxDepth = 8;   // guards against A -> B -> A parent loops in configs
        private static int _depth;

        [HarmonyPrefix]
        private static void Prefix(Gun gun, out int __preChildrenCount)
        {
            __preChildrenCount = gun.ChildLaunchers.Count;
        }

        [HarmonyPostfix]
        private static void Postfix(Gun gun, int gunStartTick, Launcher parentLauncher, int __preChildrenCount)
        {
            // If this has no parents (is a top level parent), skip
            if (parentLauncher == null)
            {
                return;
            }

            // Avoid recursion
            int postChildrenCount = gun.ChildLaunchers.Count;   
            if (__preChildrenCount >= postChildrenCount)
            {
                return;
            }

            if (_depth >= MaxDepth)
            {
                Debug.LogError("Gun '" + gun.Name + "': child piece nesting deeper than " + MaxDepth + " (ParentPiece loop?)");
                return;
            }

            _depth++;
            try
            {
                for (int k = __preChildrenCount; k < postChildrenCount; k++)
                {
                    Launcher child = gun.ChildLaunchers[k];
                    if (!child.Piece.IsParentPieceType2)
                    {
                        continue;
                    }

                    foreach (Piece grandChild in child.Piece.ChildPiecesType2)
                    {
                        GunManager.CalcLauncher(gun, gunStartTick, grandChild, child);
                    }
                }
            }
            finally
            {
                _depth--;
            }
        }
    }

    /// <summary>
    /// ==========================================================
    /// Exception for Children pieces fired before spawned parents
    /// ==========================================================
    /// <br></br>
    /// Bug:
    /// If a child piece has a StartTime that spawns it before all of its parent's bullets have spawned,
    /// (For example, a piece with lots of Groups or long GIntervals)
    /// the child tries to shoot first. 
    /// 
    /// The game checks `parent.Active` assuming the parent projectile exists in the world. 
    /// However, `Active` is set to true the moment a launcher is constructed—long before 
    /// it actually fires. Since the parent hasn't fired yet, `parent.Projectile` is null, 
    /// causing a NullReferenceException when accessing its transform.
    /// 
    /// Fix:
    /// Skip firing the child launcher if its parent has not yet spawned a projectile.
    /// </summary>
    [HarmonyPatch(typeof(GunManager), nameof(GunManager.LauncherShoot))]
    public static class SkipUnspawnedParent
    {
        [HarmonyPrefix]
        private static bool Prefix(Launcher launcher)
        {
            Launcher parent = launcher.ParentLauncher;

            // The bug condition: A child tried to fire, but its parent hasn't actually spawned a projectile yet
            if (parent != null && parent.Active && parent.Projectile == null)
            {
                // Cancel this shot to prevent a crash
                return false;
            }

            // Otherwise, shoot normally
            return true;
        }
    }

    /// <summary>
    /// ===================
    /// Wrong bodysfx check
    /// ===================
    /// <br></br>
    /// Bug: The original code is this:
    /// PlaySfx(Piece.LaunchSfx.IsNullOrEmpty() ? Config.HitBodySfx : Piece.HitBodySfx)
    /// 
    /// So Piece.HitBodySfx is ignored unless LaunchSfx is ALSO set, 
    /// and setting LaunchSfx but not HitBodySfx plays an empty sfx.
    /// 
    /// Fix:
    /// Transpile to replace any function that uses the piece's LaunchSfx with using HitbodySfx instead.
    /// </summary>
    [HarmonyPatch(typeof(Bullet), nameof(Bullet.HitBody))]
    public static class HitBodySfxFix
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var launchSfx = AccessTools.PropertyGetter(typeof(Piece), nameof(Piece.LaunchSfx));
            var hitBodySfx = AccessTools.PropertyGetter(typeof(Piece), nameof(Piece.HitBodySfx));
            foreach (CodeInstruction ins in code)
            {
                if (ins.Calls(launchSfx))
                {
                    ins.operand = hitBodySfx;
                }

                yield return ins;
            }
        }
    }
}
