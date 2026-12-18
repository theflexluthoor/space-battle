# ADR-0005: Сводная матрица «Паттерны GoF / принципы SOLID → классы проекта» (для защиты)

Документ фиксирует точное соответствие архитектурных принципов, паттернов проектирования (GoF, DDD, Enterprise) и требований курса ООАиП (`PRAC05`, `PRAC06`, `LEC07`) конкретным классам кодовой базы **Space Battle**.

## 1. Паттерны проектирования (GoF и Enterprise)

| Паттерн | Назначение в проекте | Конкретные классы и интерфейсы |
|---|---|---|
| **Command + MacroCommand + Null Object** | Инкапсуляция действий кораблей, композиция без наследования, O(1)-отмена | `IBattleCommand`, `MoveShipCommand`, `RotateShipCommand`, `LaunchMissileCommand`, `MacroBattleCommand`, `NullBattleCommand`, `ScopedBattleCommand` |
| **Bridge** | Отмена/подмена запланированной команды в очереди без перестройки очереди | `BridgeBattleCommand` (`SpaceBattle.Rules.Commands`) |
| **Builder (без `Build()` в интерфейсе)** | Пошаговая валидируемая сборка флотилий и шины правил с композицией билдеров | `IFleetCompositionBuilder` / `FleetCompositionBuilder`, `IRuleBusBuilder` / `RuleBusBuilder` |
| **Strategy** | Взаимозаменяемые политики физики, урона, видимости, победы, ботов, рейтинга, анти-слива | `ICollisionDetector` / `ContinuousCollisionDetector`, `IDamageModel` / `ShieldFirstDamageModel`, `IVictoryConditionsPolicy`, `ISensorVisibilityPolicy`, `IBotCommandSource` (`HunterBot`, `KiterBot`, `SniperBot`), `IRatingCalculator` / `EloRatingCalculator`, `IAntiWinTradingPolicy`, `IMeteoriteImpactPolicy`, `IRefuelingTargetSelector`, `IFuelActionCostPolicy` |
| **Chain of Responsibility / Pipeline / Interceptor** | Детерминированная обработка команд и фаз такта плагинами с short-circuit (`HS-9`) | `IRuleExecutionPipeline`, `NoOpRuleExecutionPipeline`, `RuleBus`, `IBattleActionInterceptor` (`FuelConsumptionInterceptor`, `AmmoConsumptionInterceptor`), `ITickPhaseHook` (`MeteoriteTickPhaseHook`, `RefuelerTickPhaseHook`) |
| **State (полиморфный, `0` `switch`)** | Жизненный цикл заправщика, профиля игрока, сезона лидерборда и рабочего потока | `IRefuelerState` / `RefuelerStates`, `IPlayerProfileState` / `PlayerProfileStates`, `ISeasonLeaderboardState` / `SeasonLeaderboardStates`, `IWorkerState` / `WorkerStates` (`Running`, `MoveTo`, `SoftStop`, `HardStop`) |
| **Proxy (Deadlock-Free Synchronization, Caching, Active Object, Forwarding)** | Потокобезопасность и миграция без блокировок внутри агрегатов (`HS-10`, `HS-11`, `LEC05`) | `OrderedLockProfileRepositoryProxy`, `DeadlockFreeLeaderboardProxy`, `BattleSessionExecutionProxy`, `GameMigrationProxy`, `HotSwapProxyRuleScope` |
| **Adapter** | Подключение внешних границ (`1, 2, 6`) без протекания инфраструктуры в домен | `QueuedBotCommandSource`, `InteractiveCommandQueueBot`, `KeyboardBotCommandSource`, `ProxyMessageQueueWriterAdapter`, `TournamentRatingAndLeaderboardConsumer`, `ConsoleBattleSpectator` |
| **Mediator** | Координация заправщиков, реестра топлива и селектора целей | `RefuelerAutopilot` |
| **Memento / Snapshot** | Транзакционный откат правил, итоговая фиксация сезона и JSON-восстановление сервера | `TransactionalStateStore`, `SeasonFinalStandings`, `ServerExecutionSnapshot`, `GameExecutionSnapshot` |
| **Facade + Composition Root + Scoped IoC** | Сборка всех контекстов и единая точка запуска демонстрационных сценариев (без GoF Singleton) | `SpaceBattleCompositionRoot`, `ScopedRuleContainer`, `ConcurrentRuleScope`, `DictionaryRuleScope`, `TournamentDemoFacade`, `BattleEndpointGateway` |
| **Publish-Subscribe / Integration Event** | Слабая межконтекстная связь `BattleCore (3) → Tournament (5)` | `IIntegrationEventPublisher`, `IIntegrationEventConsumer<T>`, `BattleSessionCompletedEvent`, `InMemoryIntegrationEventBus` |

## 2. Принципы SOLID и правила курса ООАиП

| Принцип / Требование | Как обеспечено и чем проверяется |
|---|---|
| **SRP (Single Responsibility)** | Однопоточные бизнес-агрегаты (`BattleSession`, `SeasonLeaderboard`, `InMemoryPlayerProfileRepository`) полностью отделены от многопоточности, которая вынесена в прокси (`BattleSessionExecutionProxy`, `DeadlockFreeLeaderboardProxy`, `OrderedLockProfileRepositoryProxy`). |
| **OCP (Open-Closed)** | Весь Контекст 4 (`Fuel`, `Ammo`, `Meteorites`, `Refueler`) и рантайм исполнения (`Execution`) добавлены новыми файлами без изменения `BattleSession` и ранее завершённых модулей; ноль ручных `switch` по типам/состояниям. |
| **LSP (Liskov Substitution)** | `IMovable` и `IRotatable` разделены (ракета движется, но не вращается); все Proxy и адаптеры (`OrderedLockProfileRepositoryProxy`, `DeadlockFreeLeaderboardProxy`, `KeyboardBotCommandSource`, `HunterBot`) полностью взаимозаменяемы с базовыми контрактами. |
| **ISP (Interface Segregation)** | Узкие порты очередей (`IMessageQueueWriter<T>` vs `IMessageQueueReader<T>`), задач (`IWorkerTask` vs `ISessionWorkerTask`), движения (`IMovable` vs `IRotatable`), перехвата (`IBattleActionInterceptor` vs `ITickPhaseHook`). |
| **DIP (Dependency Inversion)** | `BattleCore` зависит от `IRuleExecutionPipeline`, `IBotCommandSource`, `TimeProvider`, `IRandomSource`; `Tournament` зависит от `IPlayerProfileRepository`, `IActiveBattleChecker`, `IAnalyticsExporter`; проверяется `BoundedContextDependencyTests`. |
| **Запрет GoF Singleton и мутабельных `static`** | Автоматически проверяется рефлексией по всем сборкам решения в `DomainConventionsTests` (`AllSolutionTypes_ShouldNotImplementClassicGoFSingleton`, `AllSolutionTypes_ShouldNotContainMutableStaticFields`). |
| **Отсутствие накопления погрешности угла** | `DiscreteAngle` (`Direction / DirectionsNumber` в `Z_N`) + пересчёт вектора скорости корабля из модуля и дискретного угла на каждом шаге (`O(1)` ошибка, без дрейфа). |
| **100% Line & Branch Coverage + 0 Warnings** | Обязательный CI-гейт (`.github/workflows/ci.yml`, `scripts/coverage.cmd`, `scripts/coverage.sh`) с `TreatWarningsAsErrors=true` и `EnforceCodeStyleInBuild=true`. |
