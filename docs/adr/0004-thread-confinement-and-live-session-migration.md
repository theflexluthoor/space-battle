# ADR-0004: Thread Confinement, паттерн State воркера, перенос игры между потоками и JSON-снимок

- **Статус:** Принято
- **Контекст:** Игровые агрегаты (`BattleSession`, `FleetAggregate`, `RuleBus`) намеренно однопоточны. Требуется выполнять десятки параллельных боёв на пуле рабочих потоков, динамически масштабировать потоки вверх и вниз, переносить активную игру на другой поток во время боя без дедлоков/потери тиков и выполнять корректный останов сервера с сохранением JSON-снимка и восстановлением (`LEC04`, `LEC05`, `PRAC03`, `PRAC05`).

## Решение

1. **Thread Confinement + ISP-очереди:**
   - Входные очереди потоков (`WorkerMailbox<IWorkerTask>`) разделены по ISP на `IMessageQueueWriter<T>` (для Endpoint/продюсеров) и `IMessageQueueReader<T>` (для воркера).
   - Внутренние очереди акторов (`SingleThreadMailbox<GameActorMessage>`, `QueuedBotCommandSource`) работают на обычной непотокобезопасной `Queue<T>` без объектов синхронизации ОС.
2. **Полиморфный автомат состояния потока (`IWorkerState`, без `switch`):**
   - `RunningWorkerState` – пачечная вычитка входной очереди + кванты справедливого кооперативного планировщика `WorkerScheduler` (активные vs ожидающие игры, таймаут сиротливых игр).
   - `MoveToWorkerState` – перенаправление сессионных задач на целевой воркер с контролем хопов.
   - `SoftStopWorkerState` – дренаж очереди и эвакуация всех игр на целевой воркер при сжатии пула (`RemoveWorkerAsync`).
   - `HardStopWorkerState` – немедленный останов с отменой оставшихся задач; возврат `null` из `ProcessIteration` завершает цикл потока.
3. **Active Object / Deadlock-Free Migration Proxy (`BattleSessionExecutionProxy`, `GameMigrationProxy`):**
   - Все операции сессии ставятся в очередь её текущего потока-владельца.
   - `MigrateToAsync(targetWorker)` помещает барьерную задачу `MigrateSessionTask`: воркер-источник снимает `GameActor` с планировщика, устанавливает `GameMigrationProxy` с path-compression и лимитом хопов `MaxForwardingHops` (защита от livelock) и передаёт актора через `ForwardNonBlocking`.
   - При переполнении целевой очереди и встречной миграции `WorkerA ↔ WorkerB` задачи буферизуются в локальном строгом FIFO `_outboundRelays` без блокировки потока – deadlock исключён.
4. **Endpoint + Graceful Shutdown + JSON-снимок (`LEC05`):**
   - `BattleEndpointGateway` выполняет O(1)-маршрутизацию `SessionId → IMessageQueueWriter` через IoC (`ScopedRuleContainer`) и применяет `SlidingWindowRateLimiter`.
   - При `ExecuteGracefulShutdownAndSnapshotAsync()` Endpoint отбрасывает пользовательские сообщения (`Endpoint.ShuttingDown`), замораживает планирование, сериализует `ServerExecutionSnapshot` (включая `ExecutedCommands`, `PendingMessages`, `PendingFleetCommands`) и мягко останавливает воркеры.
   - `BattleExecutionServer.RestoreFromSnapshotAsync` через IoC-стратегию `"Execution.SnapshotSessionRestorer"` детерминированно воссоздаёт сессии и доигрывает бой с битовой точностью.

## Последствия

- **Плюсы:** доказана реальная смена `Environment.CurrentManagedThreadId` и 100% детерминизм боя до/после миграции и после JSON-рестарта; `0` блокировок внутри `BattleCore` и `Rules`.
- **Минусы:** требуется явная барьерная синхронизация при эвакуации воркеров и корректная сериализация всех команд/сообщений.
