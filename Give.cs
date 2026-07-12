using System.Collections.Generic;
using System.Linq;
using Oxide.Core.Libraries.Covalence;

namespace Oxide.Plugins
{
    [Info("Give", "CustomDev", "1.0.3")]
    [Description("Выдача предметов себе или другим игрокам через консоль/чат по привилегии.")]
    public class Give : RustPlugin
    {
        #region Поля

        private const string PermUse = "give.use";       // выдавать себе
        private const string PermUseOthers = "give.others"; // выдавать другим игрокам

        #endregion

        #region Хуки

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
            permission.RegisterPermission(PermUseOthers, this);
        }

        #endregion

        #region Доступ

        private bool HasAccess(BasePlayer player)
        {
            return player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermUse);
        }

        private bool HasAccessOthers(BasePlayer player)
        {
            return player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermUseOthers);
        }

        #endregion

        #region Команды

        // Чат-команда: /give <shortname> [количество] [ник/steamid] [skinId]
        [ChatCommand("give")]
        private void CmdGiveChat(BasePlayer player, string cmd, string[] args)
        {
            if (!HasAccess(player))
            {
                SendReply(player, "У вас нет доступа к этой команде.");
                return;
            }

            HandleGive(player, args);
        }

        // Консольная команда: give <shortname> [количество] [ник/steamid] [skinId]
        // Работает и из F1-консоли, и из RCON
        [ConsoleCommand("give")]
        private void CmdGiveConsole(ConsoleSystem.Arg arg)
        {
            var player = arg.Connection?.player as BasePlayer;

            // Если команда пришла из серверной консоли/RCON (player == null) — доступ всегда разрешён
            if (player != null && !HasAccess(player))
            {
                arg.ReplyWith("У вас нет доступа к этой команде.");
                return;
            }

            string fullString = arg.FullString.ToString();
            string[] parsedArgs = !string.IsNullOrEmpty(fullString)
                ? fullString.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries)
                : new string[0];

            HandleGive(player, parsedArgs, arg);
        }

        #endregion

        #region Логика выдачи

        private void HandleGive(BasePlayer sender, string[] args, ConsoleSystem.Arg consoleArg = null)
        {
            if (args == null || args.Length == 0)
            {
                Reply(sender, consoleArg, "Использование: give <shortname> [количество] [ник/steamid] [skinId]");
                return;
            }

            string shortname = args[0];
            int amount = 1;
            BasePlayer target = sender;
            ulong skinId = 0;

            if (args.Length >= 2 && int.TryParse(args[1], out int parsedAmount))
                amount = parsedAmount;

            // Указан получатель (если это не сам отправитель — нужно доп. право give.others)
            if (args.Length >= 3)
            {
                var found = FindPlayer(args[2]);
                if (found == null)
                {
                    Reply(sender, consoleArg, $"Игрок '{args[2]}' не найден.");
                    return;
                }

                if (found != sender)
                {
                    if (sender != null && !HasAccessOthers(sender))
                    {
                        Reply(sender, consoleArg, "У вас нет права выдавать предметы другим игрокам.");
                        return;
                    }
                }

                target = found;
            }

            if (target == null)
            {
                Reply(sender, consoleArg, "Не удалось определить получателя (команда выполнена из консоли сервера без указания игрока).");
                return;
            }

            if (args.Length >= 4)
                ulong.TryParse(args[3], out skinId);

            var itemDef = ItemManager.FindItemDefinition(shortname);
            if (itemDef == null)
            {
                Reply(sender, consoleArg, $"Предмет с shortname '{shortname}' не найден.");
                return;
            }

            if (amount <= 0) amount = 1;

            var item = ItemManager.CreateByItemID(itemDef.itemid, amount, skinId);
            if (item == null)
            {
                Reply(sender, consoleArg, "Не удалось создать предмет.");
                return;
            }

            if (!target.inventory.GiveItem(item))
            {
                // Инвентарь полон — роняем предмет под ноги игроку
                item.Drop(target.transform.position, UnityEngine.Vector3.zero);
            }

            Reply(sender, consoleArg, $"Выдано: {itemDef.displayName.english} x{amount} игроку {target.displayName}.");

            if (target != sender)
                SendReply(target, $"Вам выдано: {itemDef.displayName.english} x{amount}.");
        }

        private BasePlayer FindPlayer(string nameOrId)
        {
            if (ulong.TryParse(nameOrId, out ulong steamId))
            {
                var byId = BasePlayer.FindByID(steamId) ?? BasePlayer.FindSleeping(steamId);
                if (byId != null) return byId;
            }

            return BasePlayer.activePlayerList
                .FirstOrDefault(p => p.displayName.IndexOf(nameOrId, System.StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void Reply(BasePlayer player, ConsoleSystem.Arg consoleArg, string message)
        {
            if (consoleArg != null)
            {
                consoleArg.ReplyWith(message);
                return;
            }

            if (player != null)
                SendReply(player, message);
        }

        #endregion
    }
}
