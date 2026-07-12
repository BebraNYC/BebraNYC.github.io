using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Oxide.Core;
using Oxide.Core.Libraries.Covalence;
using Rust;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("NotSteam", "Blackbox", "2.0.5")]
    [Description("Обход проверки Steam, пираты + лицензия, консоль для админов")]
    public class NotSteam : RustPlugin
    {
        #region Configuration
        private ConfigData config;

        private class ConfigData
        {
            public bool AllowPirates { get; set; } = true;
            public bool AllowLicensed { get; set; } = true;
            public bool UseFakeSteamID { get; set; } = true;
            public List<string> AdminNames { get; set; } = new List<string>();
            public List<ulong> AdminSteamIDs { get; set; } = new List<ulong>();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<ConfigData>();
                if (config == null)
                    LoadDefaultConfig();
            }
            catch
            {
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void LoadDefaultConfig()
        {
            config = new ConfigData
            {
                AdminNames = new List<string> { "YourName", "FriendName" },
                AdminSteamIDs = new List<ulong> { 76561198000000000 }
            };
        }

        protected override void SaveConfig() => Config.WriteObject(config);
        #endregion

        #region Hooks
        private void Init()
        {
            permission.RegisterPermission("notsteam.admin", this);
        }

        private object CanClientLogin(Network.Connection connection)
        {
            if (connection == null) return null;

            bool isLicensed = connection.ownerid != 0 && connection.ownerid != 76561197960265728UL;

            if (isLicensed && config.AllowLicensed)
                return null;
            if (!isLicensed && config.AllowPirates)
                return null;

            return "Доступ запрещён";
        }

        private void OnPlayerInit(BasePlayer player)
        {
            if (player == null) return;

            if (config.UseFakeSteamID && (player.UserIDString == "0" || player.UserIDString == "76561197960265728"))
            {
                ulong fakeId = GenerateFakeSteamID(player.displayName);
                SetPlayerSteamID(player, fakeId);
                Puts($"Пирату {player.displayName} присвоен фейковый SteamID: {fakeId}");
            }

            // Проверка админ-прав
            bool hasAdminByName = config.AdminNames.Any(name => string.Equals(name, player.displayName, StringComparison.OrdinalIgnoreCase));
            bool hasAdminByID = config.AdminSteamIDs.Contains(player.userID);

            if (hasAdminByName || hasAdminByID)
            {
                permission.GrantUserPermission(player.UserIDString, "notsteam.admin", this);
                player.SetPlayerFlag(BasePlayer.PlayerFlags.IsAdmin, true);
                Puts($"Игрок {player.displayName} получил админ-права через NotSteam");
            }
        }

        private void SetPlayerSteamID(BasePlayer player, ulong newId)
        {
            FieldInfo field = typeof(BasePlayer).GetField("_userID", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
                field = typeof(BasePlayer).GetField("userID", BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                PrintError("Не удалось найти поле для SteamID, фейковый ID не установлен");
                return;
            }
            field.SetValue(player, newId);

            if (player.net?.connection != null)
            {
                player.net.connection.userid = newId;
                player.net.connection.ownerid = newId;
            }
        }

        private ulong GenerateFakeSteamID(string name)
        {
            uint hash = (uint)name.GetHashCode();
            ulong baseId = 76561197960265728UL;
            ulong suffix = (ulong)(hash & 0x7FFFFFFF) * 2;
            return baseId + suffix;
        }
        #endregion
    }
}
