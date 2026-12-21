# ADR-0004: Thread Confinement, паттерн State воркера, перенос игры между потоками и JSON-снимок

- **Статус:** Принято
- **Контекст:** Игровые агрегаты (`BattleSession`, `FleetAggregate`, `RuleBus`) намеренно однопоточны. Требуется выполнять десятки параллельных боёв на пуле рабочих потоков, динамически масштабировать потоки вверх и вниз, переносить активную игру на другой поток во время боя без дедлоков/потери тиков и выполнять корректный останов сервера с сохранением JSON-снимка и восстановлением (`LEC04`, `LEC05`, `PRAC03`, `PRAC05`).

## Решение

1. **Thread Confinement + ISP-очереди:**
   - Входные очереди потоков (`WorkerMailbox<IWorkerTask>`) разделены по ISP на `IMessageQueueWriter<T>` (для Endpoint/продюсеров) и `IMessageQueueReader<T>` (для воркера).
   - Внутренние очереди акторов (`SingleThreadMailbox<GameActorMessage>`, `QueuedBotCommandSource`) работают на обычной непотокобезопасной `Queue<T>` без объектов синхронизации ОС.
2. **Полиморфный автомат состояния потока (`IWorkerState`, без `switch`):**
   - `RunningWorkerState` – пачечная вычитка входной очереди, изоляция отказов пользовательских задач (fault isolation), кванты справедливого кооперативного планировщика `WorkerScheduler` (дедупликация активных игр, активные vs ожидающие игры, таймаут сиротливых игр) и TTL-очистка устаревших прокси миграции `_migrationProxies`.
   - `MoveToWorkerState` – перенаправление сессионных задач и эвакуация активных игр на целевой воркер с контролем хопов.
   - `SoftStopWorkerState` – дренаж очереди и эвакуация всех игр на целевой воркер при сжатии пула (`RemoveWorkerAsync`).
   - `HardStopWorkerState` – немедленный останов с отменой оставшихся задач; возврат `null` из `ProcessIteration` завершает цикл потока.
3. **Active Object / Deadlock-Free Migration Proxy (`BattleSessionExecutionProxy`, `GameMigrationProxy`):**
   - Все операции сессии ставятся в очередь её текущего потока-владельца; сообщения `SubmitFleetCommandMessage` и `AdvanceTickMessage` поддерживают проверку поколения шага `ExpectedTickGeneration` (отброс устаревших сообщений).
   - `MigrateToAsync(targetWorker)` помещает барьерную задачу `MigrateSessionTask`: воркер-источник снимает `GameActor` с планировщика, устанавливает `GameMigrationProxy` с path-compression, TTL-истечением и лимитом хопов `MaxForwardingHops` (защита от livelock) и передаёт актора через `ForwardNonBlocking`.
   - При переполнении целевой очереди и встречной миграции `WorkerA ↔ WorkerB` задачи буферизуются в локальном `_outboundRelays` без блокировки потока – deadlock исключён.
4. **Endpoint + Graceful Shutdown + JSON-снимок и межпроцессная миграция (`LEC05`):**
   - `BattleEndpointGateway` выполняет O(1)-маршрутизацию `SessionId → IMessageQueueWriter` через IoC (`ScopedRuleContainer`) и применяет `SlidingWindowRateLimiter`; для живого взаимодействия также доступен двусторонний WebSocket `/ws`, а пропускная способность `1W vs 3W` измеряется синтетическим бенчмарком `EndpointLoadBenchmark`.
   - При `ExecuteGracefulShutdownAndSnapshotAsync()` Endpoint отбрасывает пользовательские сообщения (`Endpoint.ShuttingDown`), замораживает планирование, сериализует `ServerExecutionSnapshot` (включая `ExecutedCommands`, `PendingMessages`, `PendingFleetCommands`) и мягко останавливает воркеры.
   - `BattleExecutionServer.RestoreFromSnapshotAsync` через IoC-стратегию `"Execution.SnapshotSessionRestorer"` воссоздаёт сессии и выполняет **детерминированный повтор команд (`deterministic command replay`)** с тика `1` по `CurrentTick` по журналу `ExecutedCommands` (не прямую десериализацию приватных полей `BattleSession`, включая перенос между процессами `PID A != PID B` в `CrossProcessMigrationRunner`). Сохраняемая очередь команд (`QueuedFleetCommand`, `SubmitFleetCommandMessage`, `GameActor.EnqueueFleetCommand`) принимает только закрытый сериализуемый набор `[JsonDerivedType]` на `IBattleCommand`, валидируемый рекурсивно через `BattleCommandSerialization.ValidateSerializable`.

## Последствия

- **Плюсы:** доказана реальная смена `Environment.CurrentManagedThreadId` и 100% детерминизм боя до/после миграции и после JSON-рестарта; `0` блокировок внутри `BattleCore` и `Rules`.
- **Минусы:** требуется явная барьерная синхронизация при эвакуации воркеров и корректная сериализация всех команд/сообщений.
