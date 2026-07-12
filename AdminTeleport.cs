using System;
using System.Collections.Generic;
using System.Linq;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("AdminTeleport", "CopilotHelper", "1.0.1")]
    [Description("Teleport plugin: admin teleport to player, teleport players to admin, multi-teleport, teleport to map mark, delays and cancel (/tpc).")]
    public class AdminTeleport : RustPlugin
    {
        #region Config
        private ConfigData configData;

        private class ConfigData
        {
            // Задержки в секундах
            public float Delay_AdminToPlayer = 2f;    // /tp <nick> (админ телепортируется к игроку)
            public float Delay_PlayerToTarget = 2f;   // /tp <nick> to <target> (игрок(и) телепортируются к цели)
            public float Delay_ToMark = 0f;           // задержка телепорта к метке (0 = моментально), можно поставить 1

            // Кто может использовать команды: по умолчанию только админы.
            // Если AllowPermissionUsers = true — пользователи с перечисленными правами смогут использовать команды.
            public bool AllowPermissionUsers = false;
            public List<string> AllowedPermissions = new List<string> { "admintp.use" };

            // Разрешить ли массовый телепорт (true/false)
            public bool AllowMassTeleport = true;

            // Разрешать ли телепортирование игрока к игроку (если нет — только к админам)
            public bool AllowPlayerToPlayerTeleport = true;

            // Safe height check при TP к метке: минимальная высота над землёй (если метка попадает под землёй, TP не произойдёт).
            // Плагин проверит Terrain.SampleHeight и поднимет точку, если нужно, чтобы избежать подземелья.
            public float MinimumGroundClearance = 1f;

            // Если true — плагин будет логировать операции в server console
            public bool Verbose = true;
        }

        protected override void LoadDefaultConfig()
        {
            configData = new ConfigData();
            SaveConfig();
            Puts("AdminTeleport: Default config created at /oxide/config/AdminTeleport.json");
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                configData = Config.ReadObject<ConfigData>();
                if (configData == null) throw new Exception();
            }
            catch
            {
                PrintWarning("AdminTeleport: Failed to load config, creating default.");
                LoadDefaultConfig();
            }
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(configData, true);
        }
        #endregion

        #region Permissions & Init
        private const string permUse = "admintp.use";

        private void Init()
        {
            LoadConfig();
            // Register perms from config
            foreach (var p in configData.AllowedPermissions)
            {
                if (!permission.PermissionExists(p, this))
                    permission.RegisterPermission(p, this);
            }
        }
        #endregion

        #region Data Structures
        private class TeleportRequest
        {
            public BasePlayer Initiator;      // кто вызвал команду (админ)
            public List<BasePlayer> Sources;  // игроки, которых нужно перенести (если пусто, можно считать Initiator)
            public BasePlayer DestinationPlayer; // цель (если телепорт к игроку)
            public Vector3 DestinationPosition; // позиция, если телепорт по координатам/метке (use when DestinationPlayer == null)
            public Timer TimerHandle;         // таймер отложенного выполнения
            public float Delay;
            public string Reason;             // для логов
        }

        // pending teleports
        private readonly List<TeleportRequest> pending = new List<TeleportRequest>();

        // per-player marker storage (fallback mode)
        private readonly Dictionary<ulong, Vector3> playerMarkers = new Dictionary<ulong, Vector3>();

        // tp2mark toggle status per player
        private readonly HashSet<ulong> tp2markMode = new HashSet<ulong>();
        #endregion

        #region Commands

        [ChatCommand("tp")]
        private void CmdTp(BasePlayer player, string command, string[] args)
        {
            if (!HasUsePermission(player))
            {
                SendReply(player, "У вас нет прав на использование /tp.");
                return;
            }

            if (args == null || args.Length == 0)
            {
                SendReply(player, "Использование: /tp <ник> [ник2 ...] [to <цель>] или /tp <ник> (чтобы админ телепортировался к игроку).");
                return;
            }

            // Parse: find 'to' token if present
            var argList = args.ToList();
            int toIndex = argList.FindIndex(s => s.Equals("to", StringComparison.OrdinalIgnoreCase));
            List<string> sourceNames;
            string destName = null;

            if (toIndex >= 0)
            {
                sourceNames = argList.Take(toIndex).ToList();
                if (toIndex + 1 < argList.Count)
                    destName = argList[toIndex + 1];
            }
            else
            {
                // no 'to' -> if one arg -> admin teleports to that nick
                // if multiple args without to -> teleport list of players to admin (if allowed)
                sourceNames = argList;
            }

            // If destName is null and there is only one source and caller is admin -> teleport admin to that player
            if (destName == null && sourceNames.Count == 1)
            {
                // admin -> player
                var target = FindPlayerByName(sourceNames[0]);
                if (target == null)
                {
                    SendReply(player, $"Игрок '{sourceNames[0]}' не найден.");
                    return;
                }

                // require permission: if caller is not admin, check allowed permission
                if (!IsAllowedToTeleport(player, target, true))
                {
                    SendReply(player, "Вы не можете телепортироваться к этому игроку.");
                    return;
                }

                StartTeleport(player, new List<BasePlayer> { player }, target.transform.position, configData.Delay_AdminToPlayer, reason: $"AdminToPlayer {player.displayName} -> {target.displayName}", destinationPlayer: target);
                return;
            }

            // If destName is present: teleport the sourceNames to destName
            if (destName != null)
            {
                var destPlayer = FindPlayerByName(destName);
                if (destPlayer == null)
                {
                    SendReply(player, $"Цель '{destName}' не найдена.");
                    return;
                }

                // check if mass teleport allowed
                if (sourceNames.Count > 1 && !configData.AllowMassTeleport)
                {
                    SendReply(player, "Массовый телепорт отключён на сервере.");
                    return;
                }

                // Build source players list
                var sources = new List<BasePlayer>();
                foreach (var s in sourceNames)
                {
                    var p = FindPlayerByName(s);
                    if (p == null)
                    {
                        SendReply(player, $"Игрок '{s}' не найден, пропускаю.");
                        continue;
                    }
                    sources.Add(p);
                }

                if (sources.Count == 0)
                {
                    SendReply(player, "Нет корректных игроков для телепорта.");
                    return;
                }

                // Permissions: allow if caller is admin or has use perm. Also if teleporting players to a player, ensure allowed
                foreach (var src in sources)
                {
                    if (!IsAllowedToTeleport(player, src, false))
                    {
                        SendReply(player, $"Вы не можете телепортировать {src.displayName}.");
                        return;
                    }
                }

                // Start teleport for all sources to destPlayer
                StartTeleport(player, sources, destPlayer.transform.position, configData.Delay_PlayerToTarget, reason: $"PlayersToPlayer by {player.displayName}", destinationPlayer: destPlayer);
                return;
            }

            // If no destName and multiple sourceNames -> teleport listed players to the caller
            if (destName == null && sourceNames.Count >= 1)
            {
                if (!configData.AllowMassTeleport && sourceNames.Count > 1)
                {
                    SendReply(player, "Массовый телепорт отключён.");
                    return;
                }

                var sources = new List<BasePlayer>();
                foreach (var s in sourceNames)
                {
                    var p = FindPlayerByName(s);
                    if (p == null)
                    {
                        SendReply(player, $"Игрок '{s}' не найден, пропускаю.");
                        continue;
                    }
                    sources.Add(p);
                }
                if (sources.Count == 0)
                {
                    SendReply(player, "Нет корректных игроков для телепорта.");
                    return;
                }

                StartTeleport(player, sources, player.transform.position, configData.Delay_PlayerToTarget, reason: $"PlayersToInitiator by {player.displayName}", destinationPlayer: player);
                return;
            }
        }

        [ChatCommand("tpc")]
        private void CmdTpc(BasePlayer player, string command, string[] args)
        {
            if (player == null) return;
            // Cancel any pending teleports where player is initiator or is in sources or is destination
            int cancelled = 0;
            lock (pending)
            {
                var toRemove = pending.Where(r =>
                    (r.Initiator != null && r.Initiator.userID == player.userID) ||
                    (r.DestinationPlayer != null && r.DestinationPlayer.userID == player.userID) ||
                    r.Sources.Any(s => s != null && s.userID == player.userID)
                ).ToList();

                foreach (var r in toRemove)
                {
                    try
                    {
                        r.TimerHandle?.Destroy();
                    }
                    catch { }
                    pending.Remove(r);
                    cancelled++;
                }
            }

            if (cancelled > 0)
            {
                SendReply(player, $"Телепортация отменена ({cancelled}).");
            }
            else
            {
                SendReply(player, "Нет ожидающих телепортов для отмены.");
            }
        }

        // Toggle tp2mark mode: player will set marker then use /tpmark
        [ChatCommand("tp2mark")]
        private void CmdTp2Mark(BasePlayer player, string cmd, string[] args)
        {
            if (!HasUsePermission(player))
            {
                SendReply(player, "У вас нет прав на использование /tp2mark.");
                return;
            }

            if (tp2markMode.Contains(player.userID))
            {
                tp2markMode.Remove(player.userID);
                SendReply(player, "Режим телепорта по метке отключен.");
            }
            else
            {
                tp2markMode.Add(player.userID);
                SendReply(player, "Режим телепорта по метке включён. Установите метку на карте и используйте /tpmark или используйте /setmark X Z для ручной установки.");
            }
        }

        // Teleport to player-specific stored marker (fallback)
        [ChatCommand("tpmark")]
        private void CmdTpMark(BasePlayer player, string cmd, string[] args)
        {
            if (!HasUsePermission(player))
            {
                SendReply(player, "У вас нет прав на использование /tpmark.");
                return;
            }

            // Try to get automatic map marker if available (see note below)
            Vector3? marker = GetPlayerMapMarker(player);
            if (!marker.HasValue)
            {
                // fallback: check stored marker from /setmark
                if (playerMarkers.TryGetValue(player.userID, out var pos))
                {
                    marker = pos;
                }
            }

            if (!marker.HasValue)
            {
                SendReply(player, "Маркер не найден. Установите метку и повторите или используйте /setmark X Z.");
                return;
            }

            var posToUse = marker.Value;
            // Ensure above terrain: sample height
            try
            {
                float groundY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(posToUse) : TerrainUtilSampleHeight(posToUse);
                posToUse.y = Math.Max(posToUse.y, groundY + configData.MinimumGroundClearance);
            }
            catch { /* ignore */ }

            // Teleport instantly or after small delay
            if (configData.Delay_ToMark <= 0f)
            {
                DoTeleportInstant(player, posToUse);
                SendReply(player, "Телепорт к метке выполнен.");
            }
            else
            {
                StartTeleport(player, new List<BasePlayer> { player }, posToUse, configData.Delay_ToMark, reason: "TeleportToMark");
            }
        }

        // setmark for fallback: /setmark x z
        [ChatCommand("setmark")]
        private void CmdSetMark(BasePlayer player, string cmd, string[] args)
        {
            if (!HasUsePermission(player))
            {
                SendReply(player, "У вас нет прав на использование /setmark.");
                return;
            }

            if (args == null || args.Length < 2)
            {
                SendReply(player, "Использование: /setmark <x> <z>");
                return;
            }

            if (!float.TryParse(args[0], out float x) || !float.TryParse(args[1], out float z))
            {
                SendReply(player, "Координаты должны быть числами.");
                return;
            }

            // In Rust coordinates: x and z map to pos.x and pos.z. We'll sample height.
            var pos = new Vector3(x, 0, z);
            try
            {
                float h = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(pos) : TerrainUtilSampleHeight(pos);
                pos.y = Math.Max(h + configData.MinimumGroundClearance, 1f);
            }
            catch { pos.y = 1f; }

            playerMarkers[player.userID] = pos;
            SendReply(player, $"Маркер сохранён: {pos.x:F1}, {pos.z:F1}. Используйте /tpmark чтобы телепортироваться.");
        }

        #endregion

        #region Teleport logic

        private void StartTeleport(BasePlayer initiator, List<BasePlayer> sources, Vector3 destination, float delay, string reason = "", BasePlayer destinationPlayer = null)
        {
            if (sources == null || sources.Count == 0) return;

            var req = new TeleportRequest
            {
                Initiator = initiator,
                Sources = sources,
                DestinationPosition = destination,
                DestinationPlayer = destinationPlayer,
                Delay = delay,
                Reason = reason
            };

            // If delay <= 0 — teleport instantly
            if (delay <= 0f)
            {
                ExecuteTeleportRequest(req);
                return;
            }

            // Inform involved players about upcoming teleport
            if (initiator != null)
            {
                // message to initiator
                SendReply(initiator, $"Телепортация начнётся через {delay} сек. Для отмены используйте /tpc");
            }

            foreach (var s in sources)
            {
                if (s == null) continue;
                // message to source: if source is not initiator, inform them
                if (s.userID != initiator.userID)
                    SendReply(s, $"Вы будете телепортированы через {delay} сек. Для отмены используйте /tpc");
            }

            // schedule
            req.TimerHandle = timer.Once(delay, () =>
            {
                // if request still in pending, execute and remove
                lock (pending)
                {
                    if (pending.Contains(req))
                    {
                        ExecuteTeleportRequest(req);
                        pending.Remove(req);
                    }
                }
            });

            lock (pending) pending.Add(req);
        }

        private void ExecuteTeleportRequest(TeleportRequest req)
        {
            if (req == null) return;
            foreach (var src in req.Sources.ToArray())
            {
                if (src == null || src.IsDead()) continue;
                try
                {
                    Vector3 destPos = req.DestinationPosition;
                    // if a destination player exists, use their current position
                    if (req.DestinationPlayer != null)
                    {
                        if (req.DestinationPlayer.IsSleeping()) // if target is sleeping we still take their position
                        {
                            // nothing special
                        }
                        destPos = req.DestinationPlayer.transform.position + Vector3.up * 1f;
                    }

                    // Ensure not inside ground: sample terrain height
                    try
                    {
                        float groundY = TerrainMeta.HeightMap != null ? TerrainMeta.HeightMap.GetHeight(destPos) : TerrainUtilSampleHeight(destPos);
                        if (destPos.y < groundY + configData.MinimumGroundClearance)
                        {
                            destPos.y = groundY + configData.MinimumGroundClearance;
                        }
                    }
                    catch { /* ignore */ }

                    // Give a brief sleeping effect to reduce teleport bugs: StartSleeping then teleport then EndSleeping
                    TrySleepPlayer(src, true);

                    // Teleport
                    DoTeleportInstant(src, destPos);

                    // End sleeping shortly after
                    timer.Once(0.2f, () => TrySleepPlayer(src, false));

                    SendReply(src, $"Вы телепортированы{(req.DestinationPlayer != null ? $" к {req.DestinationPlayer.displayName}" : "")}.");
                    if (req.Initiator != null && req.Initiator != src)
                        SendReply(req.Initiator, $"Игрок {src.displayName} телепортирован.");
                    if (configData.Verbose)
                        Puts($"AdminTeleport: Teleported {src.displayName} to {destPos} (reason: {req.Reason})");
                }
                catch (Exception ex)
                {
                    PrintError($"AdminTeleport: error teleporting {src?.displayName}: {ex}");
                }
            }
        }

        private void DoTeleportInstant(BasePlayer player, Vector3 pos)
        {
            try
            {
                player.Teleport(pos);
                player.SendNetworkUpdateImmediate();
            }
            catch (Exception ex)
            {
                PrintError($"AdminTeleport: DoTeleportInstant error for {player.displayName}: {ex}");
            }
        }

        // Try to set/unset sleeping flag for player.
        private void TrySleepPlayer(BasePlayer player, bool sleep)
        {
            if (player == null) return;
            try
            {
                if (sleep)
                {
                    player.StartSleeping();
                }
                else
                {
                    player.EndSleeping();
                }
            }
            catch
            {
                try { player.SetPlayerFlag(BasePlayer.PlayerFlags.Sleeping, sleep); } catch { }
            }
        }

        #endregion

        #region Helpers

        private bool HasUsePermission(BasePlayer player)
        {
            if (player == null) return false;
            if (player.IsAdmin) return true;
            if (configData.AllowPermissionUsers)
            {
                foreach (var p in configData.AllowedPermissions)
                    if (permission.UserHasPermission(player.UserIDString, p)) return true;
            }
            return false;
        }

        private bool IsAllowedToTeleport(BasePlayer caller, BasePlayer subject, bool teleportInitiatorToTarget)
        {
            // Basic check: caller must be admin or have permission
            if (!HasUsePermission(caller)) return false;

            // If teleportInitiatorToTarget true -> admin teleports self to target; allow always for admin
            // If teleporting other players -> ensure server allows it; additional checks can be added
            return true;
        }

        // name matching helper: supports partial match and steamid exact
        private BasePlayer FindPlayerByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            name = name.Trim();

            // If numeric (steamid) try to find by id
            if (ulong.TryParse(name, out ulong id))
            {
                var byId = BasePlayer.activePlayerList.FirstOrDefault(p => p.userID == id);
                if (byId != null) return byId;
            }

            // Exact display name
            var exact = BasePlayer.activePlayerList.FirstOrDefault(p => p.displayName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;

            // Partial match
            var partial = BasePlayer.activePlayerList.FirstOrDefault(p => p.displayName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
            if (partial != null) return partial;

            // Also try by username (if available)
            var byAuth = BasePlayer.activePlayerList.FirstOrDefault(p => p.UserIDString.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (byAuth != null) return byAuth;

            return null;
        }

        // Try to get player's map marker (automatic) — NOTE: many Oxide builds do NOT provide a hook to fetch client's placed map marker.
        // This stub attempts to use a hypothetical API. If unavailable, returns null and plugin will use stored marker via /setmark.
        private Vector3? GetPlayerMapMarker(BasePlayer player)
        {
            try
            {
                // Hypothetical hook usage - many servers won't support it.
                // If you have a map-marker plugin that triggers a hook, integrate with that plugin or use /setmark.
                // Return null if automatic retrieval is not implemented.
                return null;
            }
            catch
            {
                return null;
            }
        }

        // Fallback height sampling if TerrainMeta not available
        private float TerrainUtilSampleHeight(Vector3 pos)
        {
            try
            {
                // Try to sample via Physics.Raycast from high above
                RaycastHit hit;
                var origin = new Vector3(pos.x, 2000f, pos.z);
                if (Physics.Raycast(origin, Vector3.down, out hit, 4000f, LayerMask.GetMask("Terrain", "World")))
                {
                    return hit.point.y;
                }
            }
            catch { }
            return pos.y;
        }

        #endregion
    }
}
