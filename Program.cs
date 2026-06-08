using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using dz_pruktikum4;

namespace dz_pruktikum4
{
    class Program
    {
        private const string LogFileName = "battle.log";
        private const string SaveFileName = "GameSaveFile.json";

        private const int MaxPlayerHP = 100;
        private const int DefaultPlayerHP = 100;
        private const int DefaultEnemyHP = 300;
        private const int AttackMin = 8;
        private const int AttackMax = 15;
        private const int HealMin = 5;
        private const int HealMax = 12;

        private static readonly Random _random = new Random();
        private static readonly string[] EventKinds = { "RAGE", "BANDAGE", "CALM" };
        private static readonly int EventMinInterval = 2;
        private static readonly int EventMaxInterval = 5;

        private const int CastDurationMs = 3000;
        private const int CastBonusDamage = 25;

        private static int _playerHP;
        private static int _enemyHP;
        private static int _tick;
        private static DateTime _startTime;
        private static GameLevel _currentLevel = GameLevel.Level3; // Можно изменить на нужный уровень

        private static CancellationTokenSource _cts;
        private static Task _clockTask;
        private static Task _eventTask;
        private static bool _isCasting = false;
        private static CancellationTokenSource _castCts;

        private static readonly object _logLock = new object();
        private static readonly BlockingCollection<string> _logQueue = new BlockingCollection<string>();

        static async Task Main(string[] args)
        {
            Console.WriteLine($"Игра запущена. Уровень: {_currentLevel}");
            Console.WriteLine("Доступные команды: attack, heal, stats" + 
                (_currentLevel >= GameLevel.Level2 ? ", log" : "") + 
                (_currentLevel >= GameLevel.Level3 ? ", cast" : "") + 
                ", exit");
            Task logWriterTask = Task.Run(ProcessLogQueue);
            await StartGameAsync();
            _cts = new CancellationTokenSource();
            _clockTask = RunGameClockAsync(_cts.Token);
            if (_currentLevel >= GameLevel.Level2)
            {
                _eventTask = RunRandomEventsAsync(_cts.Token);
            }
            await GameLoopAsync();
            _cts.Cancel();
            try
            {
                await Task.WhenAll(_clockTask, _eventTask);
            }
            catch (OperationCanceledException) { }

            _logQueue.CompleteAdding();
            await logWriterTask;

            Console.WriteLine("Игра завершена.");
        }

        static async Task StartGameAsync()
        {
            bool fileExists = File.Exists(LogFileName);
            bool saveExists = File.Exists(SaveFileName);

            if (!fileExists || !saveExists)
            {
                StartNewGame();
                await WriteLogAsync("GAME_START", "fresh=true");
                Console.WriteLine("Начата новая игра");
            }
            else
            {
                Console.WriteLine("1 — Начать заново");
                Console.WriteLine("2 — Продолжить");
                Console.Write("Ваш выбор: ");
                string choice = Console.ReadLine();

                if (choice == "1")
                {
                    StartNewGame();
                    await WriteLogAsync("GAME_START", "fresh=true");
                    Console.WriteLine("Начата новая игра");
                }
                else
                {
                    await LoadGameAsync();
                    var stats = await GetHistoryStatsAsync();
                    Console.WriteLine($"История: ATTACK={stats.attack}, HEAL={stats.heal}, EVENT={stats.evnet}, CAST_CANCELLED={stats.castCancelled}, CAST_SUCCESS={stats.castSuccess}");
                    Console.WriteLine($"Загружена игра: PlayerHP={_playerHP}, EnemyHP={_enemyHP}, Tick={_tick}");
                }
            }
        }

        static void StartNewGame()
        {
            _playerHP = DefaultPlayerHP;
            _enemyHP = DefaultEnemyHP;
            _tick = 0;
            _startTime = DateTime.UtcNow;
            if (File.Exists(LogFileName))
                File.Delete(LogFileName);
            if (File.Exists(SaveFileName))
                File.Delete(SaveFileName);

            SaveGameState();
        }

        static async Task LoadGameAsync()
        {
            try
            {
                string json = await File.ReadAllTextAsync(SaveFileName);
                var saveData = JsonSerializer.Deserialize<GameSaveData>(json);
                if (saveData != null)
                {
                    _playerHP = saveData.PlayerHP;
                    _enemyHP = saveData.EnemyHP;
                    _tick = saveData.Tick;
                    _startTime = saveData.StartTime;
                }
                else
                {
                    StartNewGame();
                }
            }
            catch
            {
                StartNewGame();
            }
        }

        static void SaveGameState()
        {
            try
            {
                var saveData = new GameSaveData
                {
                    PlayerHP = _playerHP,
                    EnemyHP = _enemyHP,
                    Tick = _tick,
                    StartTime = _startTime,
                    CastAttempts = 0
                };
                string json = JsonSerializer.Serialize(saveData);
                File.WriteAllText(SaveFileName, json);
            }
            catch { /* Игнорируем ошибки сохранения */ }
        }

        static async Task WriteLogAsync(string type, string details)
        {
            string timestamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string elapsed = $"elapsed={(DateTime.UtcNow - _startTime).TotalSeconds:F1}";
            string logLine = $"{timestamp} | {type} | {elapsed} | {details}";

            _logQueue.Add(logLine);
            await Task.CompletedTask;
        }

        static void ProcessLogQueue()
        {
            foreach (var logLine in _logQueue.GetConsumingEnumerable())
            {
                lock (_logLock)
                {
                    File.AppendAllText(LogFileName, logLine + Environment.NewLine);
                }
            }
        }

        static async Task RunGameClockAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(1000, token);
                _tick++;
                SaveGameState();
            }
        }

        static async Task RunRandomEventsAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested && _enemyHP > 0 && _playerHP > 0)
            {
                int delay = _random.Next(EventMinInterval, EventMaxInterval + 1) * 1000;
                await Task.Delay(delay, token);

                if (_enemyHP <= 0 || _playerHP <= 0) break;

                string kind = EventKinds[_random.Next(3)];
                int hpDelta = 0;

                switch (kind)
                {
                    case "RAGE":
                        hpDelta = -_random.Next(2, 7);
                        int oldHP = _playerHP;
                        _playerHP = Math.Max(0, _playerHP + hpDelta);
                        hpDelta = _playerHP - oldHP;
                        await WriteLogAsync("EVENT", $"kind=RAGE hpDelta={hpDelta} playerHP={_playerHP}");
                        Console.WriteLine($"Событие: Ярость врага! Вы теряете {-hpDelta} HP. Текущее HP: {_playerHP}");

                        // Прерывание каста
                        if (_isCasting && _castCts != null)
                        {
                            _castCts.Cancel();
                            await WriteLogAsync("CAST_CANCELLED", "reason=rage");
                            Console.WriteLine("Каст прерван яростью врага!");
                            _isCasting = false;
                        }
                        break;

                    case "BANDAGE":
                        hpDelta = _random.Next(1, 5);
                        _playerHP = Math.Min(MaxPlayerHP, _playerHP + hpDelta);
                        await WriteLogAsync("EVENT", $"kind=BANDAGE hpDelta={hpDelta} playerHP={_playerHP}");
                        Console.WriteLine($"Событие: Найден бинт! Вы восстанавливаете {hpDelta} HP. Текущее HP: {_playerHP}");
                        break;

                    case "CALM":
                        await WriteLogAsync("EVENT", "kind=CALM hpDelta=0");
                        Console.WriteLine("Событие: Тишина... Ничего не происходит.");
                        break;
                }

                SaveGameState();

                if (_playerHP <= 0)
                {
                    await EndGameAsync("Противник");
                    _cts.Cancel();
                    return;
                }
            }
        }

        static async Task GameLoopAsync()
        {
            while (_playerHP > 0 && _enemyHP > 0)
            {
                Console.Write("\nВведите команду: ");
                string command = Console.ReadLine()?.ToLower().Trim();

                switch (command)
                {
                    case "attack":
                        await AttackAsync();
                        break;
                    case "heal":
                        await HealAsync();
                        break;
                    case "stats":
                        ShowStats();
                        break;
                    case "log":
                        if (_currentLevel >= GameLevel.Level2)
                            await ShowLogAsync();
                        else
                            Console.WriteLine("Команда недоступна на этом уровне");
                        break;
                    case "cast":
                        if (_currentLevel >= GameLevel.Level3)
                            await CastAsync();
                        else
                            Console.WriteLine("Команда недоступна на этом уровне");
                        break;
                    case "exit":
                        await ExitGameAsync();
                        return;
                    default:
                        Console.WriteLine("Неизвестная команда");
                        break;
                }

                if (_enemyHP <= 0)
                {
                    await EndGameAsync("Игрок");
                    return;
                }
                if (_playerHP <= 0)
                {
                    await EndGameAsync("Противник");
                    return;
                }
            }
        }

        static async Task AttackAsync()
        {
            int damage = _random.Next(AttackMin, AttackMax + 1);
            _enemyHP = Math.Max(0, _enemyHP - damage);
            await WriteLogAsync("ATTACK", $"dmg={damage} enemyHP={_enemyHP} playerHP={_playerHP}");
            Console.WriteLine($"Вы нанесли {damage} урона. Противник: {_enemyHP} HP");
            SaveGameState();
        }

        static async Task HealAsync()
        {
            int heal = _random.Next(HealMin, HealMax + 1);
            int oldHP = _playerHP;
            _playerHP = Math.Min(MaxPlayerHP, _playerHP + heal);
            int actualHeal = _playerHP - oldHP;
            await WriteLogAsync("HEAL", $"value={actualHeal} playerHP={_playerHP}");
            Console.WriteLine($"Вы восстановили {actualHeal} HP. Текущее HP: {_playerHP}");
            SaveGameState();
        }

        static void ShowStats()
        {
            Console.WriteLine($"PlayerHP: {_playerHP}/{MaxPlayerHP}");
            Console.WriteLine($"EnemyHP: {_enemyHP}");
            Console.WriteLine($"Tick: {_tick}");
        }

        static async Task ShowLogAsync()
        {
            if (!File.Exists(LogFileName))
            {
                Console.WriteLine("Лог не найден");
                return;
            }

            var lines = await File.ReadAllLinesAsync(LogFileName);
            int take = Math.Min(10, lines.Length);
            var lastLines = lines.Skip(lines.Length - take);

            Console.WriteLine($"\n--- Последние {take} строк лога ---");
            foreach (var line in lastLines)
            {
                Console.WriteLine(line);
            }
        }

        static async Task CastAsync()
        {
            if (_isCasting)
            {
                Console.WriteLine("Вы уже кастуете заклинание!");
                return;
            }

            _isCasting = true;
            _castCts = new CancellationTokenSource();
            await WriteLogAsync("CAST_START", $"durationMs={CastDurationMs}");

            Console.WriteLine("Начинается каст заклинания (3 секунды)...");

            try
            {
                for (int i = 0; i < CastDurationMs / 1000; i++)
                {
                    await Task.Delay(1000, _castCts.Token);
                    Console.WriteLine($"Каст... {i + 1}/3 секунд");
                }

                int bonusDamage = CastBonusDamage;
                _enemyHP = Math.Max(0, _enemyHP - bonusDamage);
                await WriteLogAsync("CAST_SUCCESS", $"bonusDmg={bonusDamage} enemyHP={_enemyHP} playerHP={_playerHP}");
                Console.WriteLine($"Каст успешен! Нанесено {bonusDamage} дополнительного урона!");
                SaveGameState();
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Каст прерван!");
            }
            finally
            {
                _isCasting = false;
                _castCts.Dispose();
                _castCts = null;
            }
        }

        static async Task EndGameAsync(string winner)
        {
            Console.WriteLine($"\nБой закончен. Победил: {winner}");

            var stats = await GetHistoryStatsAsync();
            Console.WriteLine($"История: ATTACK={stats.attack}, HEAL={stats.heal}, EVENT={stats.evnet}, CAST_CANCELLED={stats.castCancelled}, CAST_SUCCESS={stats.castSuccess}");
            try
            {
                if (File.Exists(LogFileName))
                    File.Delete(LogFileName);
                if (File.Exists(SaveFileName))
                    File.Delete(SaveFileName);
            }
            catch { /* Игнорируем ошибки удаления */ }

            _cts?.Cancel();
        }

        static async Task ExitGameAsync()
        {
            Console.WriteLine("Сохранение игры...");
            SaveGameState();
            await WriteLogAsync("GAME_EXIT", $"playerHP={_playerHP} enemyHP={_enemyHP} tick={_tick}");
            Console.WriteLine("Игра сохранена. До свидания!");
            _cts?.Cancel();
        }

        static async Task<(int attack, int heal, int evnet, int castCancelled, int castSuccess)> GetHistoryStatsAsync()
        {
            int attack = 0, heal = 0, evnet = 0, castCancelled = 0, castSuccess = 0;

            if (!File.Exists(LogFileName))
                return (0, 0, 0, 0, 0);

            var lines = await File.ReadAllLinesAsync(LogFileName);
            foreach (var line in lines)
            {
                if (line.Contains("| ATTACK |"))
                    attack++;
                else if (line.Contains("| HEAL |"))
                    heal++;
                else if (line.Contains("| EVENT |"))
                    evnet++;
                else if (line.Contains("| CAST_CANCELLED |"))
                    castCancelled++;
                else if (line.Contains("| CAST_SUCCESS |"))
                    castSuccess++;
            }

            return (attack, heal, evnet, castCancelled, castSuccess);
        }
    }
}
