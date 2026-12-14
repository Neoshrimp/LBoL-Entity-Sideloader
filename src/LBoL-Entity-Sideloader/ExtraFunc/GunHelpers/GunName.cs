using System.Collections.Generic;
using System.Linq;
using LBoL.ConfigData;
using LBoL.Presentation.Bullet;

namespace LBoLEntitySideloader.ExtraFunc.GunHelpers
{
    public static class GunNameID
    {
        private const string FallbackGun = "Instant";
        private static GunConfig[] _cachedSource;
        private static Dictionary<int, string> _byId;
        /// <summary>
        /// <para>
        ///To get a list of all the in-game gun IDs:
        ///</para>
        /// 1) Install debug mode<br/>
        /// 2) Start an enemy encounter<br/>
        /// 3) Click F2<br/>
        /// 4) Select "gun test"<br/>
        /// 5) This will open a menu with all the gun options in the game. The IDs are located on the left of the gun names.<br/>
        /// </summary>
        /// <param name="id"></param>
        /// <returns></returns>
        public static string GetGunFromId(int id)
        {
            // accessing GunConfig.AllGuns calls this. So call it here just to be safe.
            ConfigDataManager.Initialize();

            var source = GunConfig._data;
            if (!ReferenceEquals(source, _cachedSource))
            {
                var map = new Dictionary<int, string>(source.Length);
                foreach (var config in source)
                    map[config.Id] = config.Name; // indexer, so a duplicate Id doesn't throw
                _byId = map;
                _cachedSource = source;
            }

            if (_byId.TryGetValue(id, out var name))
                return name;

            UnityEngine.Debug.LogWarning(
                $"[GunNameID] Gun id {id} doesn't exist; falling back to '{FallbackGun}'. Check that the ID is correct and that the mod registering it (if any) has loaded.");
            return FallbackGun;
        }
    }
}