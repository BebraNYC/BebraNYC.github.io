using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("Spawn", "CustomDev", "1.1.1")]
    [Description("Спавн техники, транспорта и любых объектов по их реальным shortname/названиям (как на rustlabs и других вики) через чат и F1-консоль.")]
    public class Spawn : RustPlugin
    {
        #region Поля

        private const string PermUse = "spawn.use";

        #endregion

        #region Хуки

        private void Init()
        {
            permission.RegisterPermission(PermUse, this);
        }

        #endregion

        #region Доступ

        private bool HasAccess(BasePlayer player)
        {
            return player.IsAdmin || permission.UserHasPermission(player.UserIDString, PermUse);
        }

        #endregion

        #region Команды

        [ChatCommand("spawn")]
        private void CmdSpawnChat(BasePlayer player, string cmd, string[] args)
        {
            if (!HasAccess(player))
            {
                SendReply(player, "У вас нет доступа к этой команде.");
                return;
            }

            HandleSpawn(player, args);
        }

        [ConsoleCommand("spawn")]
        private void CmdSpawnConsole(ConsoleSystem.Arg arg)
        {
            var player = arg.Connection?.player as BasePlayer;

            // Вызов из серверной консоли/RCON без привязки к игроку — разрешаем всегда
            if (player != null && !HasAccess(player))
            {
                arg.ReplyWith("У вас нет доступа к этой команде.");
                return;
            }

            string fullString = arg.FullString.ToString();
            string[] parsedArgs = !string.IsNullOrEmpty(fullString)
                ? fullString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                : new string[0];

            HandleSpawn(player, parsedArgs, arg);
        }

        #endregion

        #region Логика спавна

        private void HandleSpawn(BasePlayer player, string[] args, ConsoleSystem.Arg consoleArg = null)
        {
            if (player == null)
            {
                Reply(null, consoleArg, "Эту команду нужно выполнять от лица игрока (нужна позиция/направление взгляда).");
                return;
            }

            if (args == null || args.Length == 0)
            {
                Reply(player, consoleArg, "Использование: /spawn <shortname/название> [количество]. Название можно взять на rustlabs.com или аналогичных вики.");
                return;
            }

            string search = args[0];
            int amount = 1;
            if (args.Length >= 2 && int.TryParse(args[1], out int parsedAmount) && parsedAmount > 0)
                amount = Mathf.Clamp(parsedAmount, 1, 10); // защита от случайного спама техники

            var searchResult = FindPrefabByName(search);

            if (searchResult == null)
            {
                Reply(player, consoleArg, $"Ничего не найдено по запросу '{search}'. Проверь точное название на rustlabs.com.");
                return;
            }

            string prefabPath;

            if (searchResult.Value.multipleMatches)
            {
                Reply(player, consoleArg,
                    $"Найдено несколько вариантов по '{search}':\n" +
                    string.Join("\n", searchResult.Value.matches.Take(15)) +
                    (searchResult.Value.matches.Count > 15 ? "\n...и ещё. Уточни запрос." : "") +
                    "\nУкажи название точнее или полный путь целиком.");
                return;
            }

            prefabPath = searchResult.Value.matches[0];

            for (int i = 0; i < amount; i++)
            {
                var position = GetSpawnPoint(player, i);
                SpawnPrefab(prefabPath, position, player.eyes.rotation);
            }

            Reply(player, consoleArg, $"Заспавнено: {search} x{amount} ({prefabPath}).");
        }

        // Ищет префаб(ы) в игровом манифесте по частичному совпадению имени файла.
        // Приоритет: точное совпадение имени файла > частичные совпадения.
        private (bool multipleMatches, List<string> matches)? FindPrefabByName(string search)
        {
            search = search.ToLowerInvariant();

            var allPaths = GameManifest.Current.entities;
            if (allPaths == null || allPaths.Length == 0) return null;

            var exactMatch = allPaths.FirstOrDefault(p =>
                System.IO.Path.GetFileNameWithoutExtension(p).Equals(search, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrEmpty(exactMatch))
                return (false, new List<string> { exactMatch });

            var partialMatches = allPaths
                .Where(p => p.ToLowerInvariant().Contains(search))
                .OrderBy(p => p.Length) // более короткие/точные пути обычно релевантнее
                .ToList();

            if (partialMatches.Count == 0) return null;
            if (partialMatches.Count == 1) return (false, partialMatches);

            return (true, partialMatches);
        }

        // Точка спавна — перед игроком, по направлению взгляда, с небольшим смещением,
        // чтобы несколько объектов при amount > 1 не спавнились друг в друге
        private Vector3 GetSpawnPoint(BasePlayer player, int index)
        {
            Vector3 forward = player.eyes.HeadForward();
            forward.y = 0f;
            forward.Normalize();

            Vector3 basePos = player.transform.position + forward * 5f + Vector3.up * 0.5f;
            Vector3 sideOffset = Vector3.Cross(forward, Vector3.up) * (index * 4f);

            RaycastHit hit;
            if (Physics.Raycast(basePos + sideOffset + Vector3.up * 5f, Vector3.down, out hit, 15f, LayerMask.GetMask("Terrain", "World", "Default")))
                return hit.point + Vector3.up * 0.5f;

            return basePos + sideOffset;
        }

        private void SpawnPrefab(string prefabPath, Vector3 position, Quaternion rotation)
        {
            var entity = GameManager.server.CreateEntity(prefabPath, position, rotation);
            if (entity == null)
            {
                PrintWarning($"Не удалось создать сущность по пути: {prefabPath}");
                return;
            }

            entity.Spawn();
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
