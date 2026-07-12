using System;
using System.Collections.Generic;
using Oxide.Core;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ChatConsole", "CopilotHelper", "1.0.1")]
    [Description("Run server/console commands from chat (e.g. /ent.kill, /inventory.give, /env.time). By default only admins can use it; can grant permission for non-admins.")]
    public class ChatConsole : RustPlugin
    {
        #region Config

        private ConfigData config;

        private class ConfigData
        {
            // Если true — разрешено выполнять команды игрокам с указанными правами (см. AllowedPermissions).
            // Если false — только админы (player.IsAdmin) могут выполнять команды.
            public bool AllowPermissionUsers = false;

            // Список permission, которые позволят игрокам (если AllowPermissionUsers = true) выполнять chat->console команды.
            // По умолчанию создаёт permission "chatconsole.use"
            public List<string> AllowedPermissions = new List<string> { "chatconsole.use" };

            // Логировать все исполненные команды в серверный лог (Puts)
            public bool LogCommands = true;

            // Отправлять ли сообщение в чат всем игрокам при исполнении команды (true) или только исполнителю (false)
            public bool NotifyEveryone = false;

            // Префикс команд: если вы хотите, чтобы команды обрабатывались только при префиксе (например "/c ent.kill"),
            // укажите префикс без слэша, например "c". Если пустая строка — обрабатываются все сообщения начинающиеся на "/".
            public string CommandPrefix = ""; // example: "c" for "/c ent.kill ..."
        }

        protected override void LoadDefaultConfig()
        {
            config = new ConfigData();
            SaveConfig();
            Puts("ChatConsole: Создан файл конфига с дефолтными значениями (/oxide/config/ChatConsole.json).");
        }

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<ConfigData>();
                if (config == null) throw new Exception();
            }
            catch
            {
                PrintWarning("ChatConsole: Ошибка чтения конфига, загружаю значения по умолчанию.");
                LoadDefaultConfig();
            }
        }

        protected override void SaveConfig()
        {
            Config.WriteObject(config, true);
        }

        #endregion

        #region Init / Permissions

        private void Init()
        {
            LoadConfig();

            // Регистрируем permissions из конфига (чтобы их можно было давать через oxide.grant)
            foreach (var perm in config.AllowedPermissions)
            {
                if (!permission.PermissionExists(perm, this))
                {
                    permission.RegisterPermission(perm, this);
                }
            }
        }

        #endregion

        #region Chat hook

        // Перехватываем сообщения в чат. Если сообщение начинается с '/' — пытаемся выполнить команду.
        // Подпись hook'а: возвращаем object. Возврат true отменяет дальнейшую обработку сообщения другим плагином/игрой.
        private object OnPlayerChat(BasePlayer player, string message, ConVar.Chat.ChatChannel channel)
        {
            try
            {
                if (player == null || string.IsNullOrEmpty(message)) return null;

                if (!message.StartsWith("/")) return null;

                // Убираем начальный слэш
                var content = message.Substring(1).Trim();
                if (string.IsNullOrEmpty(content)) return null;

                // Если задан префикс команд (например "c"), то требуем, чтобы первое слово было префиксом.
                if (!string.IsNullOrEmpty(config.CommandPrefix))
                {
                    // Префикс с пробелом: "/c ent.kill ..." либо "/cent.kill" ? Будем поддерживать форму "/c ..."
                    var parts = content.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) return null;
                    var first = parts[0];
                    if (!string.Equals(first, config.CommandPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        // Не наш префикс — пропускаем
                        return null;
                    }
                    // Содержимое команды — всё после префикса
                    content = parts.Length > 1 ? parts[1].Trim() : "";
                    if (string.IsNullOrEmpty(content)) return null;
                }

                // Проверка прав: либо админ, либо в AllowedPermissions (и AllowPermissionUsers = true)
                bool allowed = player.IsAdmin;
                if (!allowed && config.AllowPermissionUsers)
                {
                    foreach (var perm in config.AllowedPermissions)
                    {
                        if (permission.UserHasPermission(player.UserIDString, perm))
                        {
                            allowed = true;
                            break;
                        }
                    }
                }

                if (!allowed)
                {
                    SendReply(player, "У вас нет прав для выполнения серверных команд через чат.");
                    return true; // блокируем сообщение, чтобы не светить команду в общий чат
                }

                // Выполняем команду на сервере
                // content — строка вида "ent.kill <args>" или "env.time 12"
                if (config.LogCommands)
                {
                    Puts($"ChatConsole: {player.displayName} ({player.userID}) executed via chat: {content}");
                }

                // Исполнение команды
                try
                {
                    // ConsoleSystem.Run выполняет команду как сервер/консоль.
                    ConsoleSystem.Run(ConsoleSystem.Option.Server, content);
                }
                catch (Exception ex)
                {
                    PrintError($"ChatConsole: Ошибка при выполнении команды '{content}': {ex}");
                    SendReply(player, $"Ошибка при выполнении команды: {ex.Message}");
                    return true;
                }

                // Уведомление
                if (config.NotifyEveryone)
                {
                    // Сообщаем всем игрокам
                    foreach (var pl in BasePlayer.activePlayerList)
                    {
                        if (pl == null) continue;
                        SendReply(pl, $"[ChatConsole] {player.displayName} executed: {content}");
                    }
                }
                else
                {
                    SendReply(player, $"[ChatConsole] Выполнено: {content}");
                }

                // Блокируем дальнейшую обработку/показ команды в чате
                return true;
            }
            catch (Exception ex)
            {
                PrintError($"ChatConsole: Exception in OnPlayerChat: {ex}");
                return null;
            }
        }

        #endregion

        #region Admin commands

        // Перезагрузить конфиг из чата (команда доступна только админу)
        [ChatCommand("chatconsole.reload")]
        private void CmdReloadConfig(BasePlayer player, string command, string[] args)
        {
            if (player == null || !player.IsAdmin)
            {
                if (player != null) SendReply(player, "Нет прав.");
                return;
            }
            LoadConfig();
            SendReply(player, "ChatConsole: config reloaded.");
        }

        #endregion
    }
}
