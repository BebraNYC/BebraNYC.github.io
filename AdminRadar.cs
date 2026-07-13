using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("AdminRadar", "CustomDev", "1.2.0")]
    [Description("ESP-инструмент для админов: трейсеры, линии взгляда, обводка через стены, дистанция и ники — для мониторинга игроков и выявления wallhack-читеров.")]
    public class AdminRadar : RustPlugin
    {
        #region Конфиг

        private ConfigData config;

        private class ConfigData
        {
            [JsonProperty("Максимальная дальность отрисовки (метры)")]
            public float MaxDrawDistance = 300f;

            [JsonProperty("Как часто обновляется отрисовка (секунды)")]
            public float TickRate = 0.2f;

            [JsonProperty("Время жизни каждого нарисованного элемента (секунды)")]
            public float DrawDuration = 0.3f;

            [JsonProperty("Длина линии взгляда игрока (метры)")]
            public float EyeTracerLength = 60f;

            [JsonProperty("Размер текста (ник и дистанция)")]
            public int TextSize = 12;

            [JsonProperty("Радиус сферы обводки (метры)")]
            public float OutlineRadius = 0.6f;
        }

        protected override void LoadDefaultConfig()
        {
            config = new ConfigData();
            SaveConfig();
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<ConfigData>();
                if (config == null) throw new System.Exception();
            }
            catch
            {
                PrintWarning("Конфигурационный файл повреждён, создаю новый.");
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(config);

        #endregion

        #region Поля

        private const string PermUse = "adminradar.use";

        // Настройки каждого админа: что именно у него включено
        private class RadarSettings
        {
            public bool Tracers;     // линия от админа до игрока
            public bool EyeTracers;  // линия взгляда игрока (куда он целится)
            public bool Outline;     // обводка (сфера) вокруг игрока
            public bool Meters;      // текст с расстоянием
            public bool Nickname;    // текст с ником над игроком

            public bool AnyEnabled => Tracers || EyeTracers || Outline || Meters || Nickname;
        }

        private readonly Dictionary<ulong, RadarSettings> radarUsers = new Dictionary<ulong, RadarSettings>();

        private Timer drawTimer;

        #endregion

        #region Хуки

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
        }

        private void OnServerInitialized()
        {
            drawTimer = timer.Every(config.TickRate, DrawLoop);
        }

        private void Unload()
        {
            drawTimer?.Destroy();
            radarUsers.Clear();
        }

        private void OnPlayerDisconnected(BasePlayer player, string reason)
        {
            radarUsers.Remove(player.userID);
        }

        #endregion

        #region Доступ и настройки

        private bool HasAccess(BasePlayer player)
        {
            return player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermUse);
        }

        private RadarSettings GetSettings(BasePlayer player)
        {
            if (!radarUsers.TryGetValue(player.userID, out var s))
            {
                s = new RadarSettings();
                radarUsers[player.userID] = s;
            }
            return s;
        }

        #endregion

        #region Команды

        [ChatCommand("wh")]
        private void CmdWhOutline(BasePlayer player, string cmd, string[] args) => ToggleFeature(player, "Outline", "Обводка игроков");

        [ChatCommand("whtracers")]
        private void CmdWhTracers(BasePlayer player, string cmd, string[] args) => ToggleFeature(player, "Tracers", "Трейсеры до игроков");

        [ChatCommand("wheyetracers")]
        private void CmdWhEyeTracers(BasePlayer player, string cmd, string[] args) => ToggleFeature(player, "EyeTracers", "Линии взгляда игроков");

        [ChatCommand("whmeters")]
        private void CmdWhMeters(BasePlayer player, string cmd, string[] args) => ToggleFeature(player, "Meters", "Дистанция в метрах");

        [ChatCommand("whnickname")]
        private void CmdWhNickname(BasePlayer player, string cmd, string[] args) => ToggleFeature(player, "Nickname", "Никнеймы над игроками");

        // Удобная команда, включающая/выключающая всё сразу
        [ChatCommand("whall")]
        private void CmdWhAll(BasePlayer player, string cmd, string[] args)
        {
            if (!HasAccess(player))
            {
                SendReply(player, "У вас нет доступа к этой команде.");
                return;
            }

            var settings = GetSettings(player);
            bool enable = !settings.AnyEnabled;

            settings.Tracers = enable;
            settings.EyeTracers = enable;
            settings.Outline = enable;
            settings.Meters = enable;
            settings.Nickname = enable;

            SendReply(player, enable ? "Радар полностью включён." : "Радар полностью выключен.");

            if (!settings.AnyEnabled)
                radarUsers.Remove(player.userID);
        }

        private void ToggleFeature(BasePlayer player, string feature, string label)
        {
            if (!HasAccess(player))
            {
                SendReply(player, "У вас нет доступа к этой команде.");
                return;
            }

            var settings = GetSettings(player);
            bool newState;

            switch (feature)
            {
                case "Outline":
                    settings.Outline = newState = !settings.Outline;
                    break;
                case "Tracers":
                    settings.Tracers = newState = !settings.Tracers;
                    break;
                case "EyeTracers":
                    settings.EyeTracers = newState = !settings.EyeTracers;
                    break;
                case "Meters":
                    settings.Meters = newState = !settings.Meters;
                    break;
                case "Nickname":
                    settings.Nickname = newState = !settings.Nickname;
                    break;
                default:
                    return;
            }

            SendReply(player, $"{label}: {(newState ? "включено" : "выключено")}");

            if (!settings.AnyEnabled)
                radarUsers.Remove(player.userID);
        }

        #endregion

        #region Цикл отрисовки

        private void DrawLoop()
        {
            if (radarUsers.Count == 0) return;

            foreach (var kvp in radarUsers.ToList())
            {
                var admin = BasePlayer.FindByID(kvp.Key);
                if (admin == null || !admin.IsConnected)
                {
                    radarUsers.Remove(kvp.Key);
                    continue;
                }

                var settings = kvp.Value;
                if (!settings.AnyEnabled) continue;

                Vector3 adminEyePos = admin.eyes.position;

                foreach (var target in BasePlayer.activePlayerList)
                {
                    if (target == admin) continue;
                    if (!target.IsConnected) continue;

                    Vector3 targetPos = target.transform.position;
                    Vector3 targetHead = target.eyes.position;

                    // Расстояние считаем один раз и сразу отсекаем игроков за пределами MaxDrawDistance —
                    // это не даёт лишним ddraw-командам уходить клиенту и не нагружает сервер/клиент вхолостую
                    float dist = Vector3.Distance(adminEyePos, targetPos);
                    if (dist > config.MaxDrawDistance) continue;

                    // Линия от админа до игрока
                    if (settings.Tracers)
                    {
                        admin.SendConsoleCommand("ddraw.line", config.DrawDuration, Color.red, adminEyePos, targetHead);
                    }

                    // Линия направления взгляда игрока — куда именно он целится
                    if (settings.EyeTracers)
                    {
                        Vector3 lookDir = target.eyes.HeadForward();
                        Vector3 lookEnd = targetHead + lookDir * config.EyeTracerLength;
                        admin.SendConsoleCommand("ddraw.arrow", config.DrawDuration, Color.yellow, targetHead, lookEnd, 0.25f);
                    }

                    // Обводка игрока сферой (ddraw рисуется поверх геометрии — видна сквозь стены и препятствия)
                    if (settings.Outline)
                    {
                        admin.SendConsoleCommand("ddraw.sphere", config.DrawDuration, Color.cyan, targetPos + Vector3.up, config.OutlineRadius);
                    }

                    // Текст с расстоянием до игрока (уменьшенный размер через rich text)
                    if (settings.Meters)
                    {
                        admin.SendConsoleCommand("ddraw.text", config.DrawDuration, Color.white, targetPos + Vector3.up * 2.2f, $"<size={config.TextSize}>{dist:0.0}m</size>");
                    }

                    // Ник игрока над головой (уменьшенный размер через rich text)
                    if (settings.Nickname)
                    {
                        admin.SendConsoleCommand("ddraw.text", config.DrawDuration, Color.green, targetPos + Vector3.up * 2.6f, $"<size={config.TextSize}>{target.displayName}</size>");
                    }
                }
            }
        }

        #endregion
    }
}
