# Space Battle

Детерминированный симулятор космических боёв и турнирной системы на `.NET 10` / `C#`, построенный в архитектуре **Event-Driven Modular Monolith** с разделением на ограниченные контексты (DDD), расширяемой шиной правил (`RuleBus`), многопоточным акторным исполнением с переносом сессий между потоками и нулевыми внешними зависимостями в доменных сборках.

## Архитектура и модули

Решение разделено на пять проектов с направленным графом зависимостей, проверяемым автоматическими архитектурными тестами (`SpaceBattle.Architecture.Tests`):

| Проект | Назначение | Зависимости |
|---|---|---|
| `src/SpaceBattle.Contracts` | Общие интеграционные контракты: Strongly Typed ID, `DomainResult` / `DomainResult<T>`, маркеры `IDomainEvent` / `IIntegrationEvent`, `BattleSessionCompletedEvent` | Нет |
| `src/SpaceBattle.BattleCore` | Ядро боевой симуляции (дискретная математика без накопления погрешности `DiscreteAngle`, каталоги кораблей и оружия, флотилии, команды, CCD-физика, модель урона, сенсоры, `BattleSession`) и подсистема многопоточного исполнения (`Execution`: `BattleWorker`, `WorkerScheduler`, `BattleSessionExecutionProxy`, `BattleExecutionServer`, JSON-снимки) | `SpaceBattle.Contracts` |
| `src/SpaceBattle.Rules` | Расширения игровых правил поверх DIP-портов `BattleCore`: `RuleBus`, топливо, боекомплект, метеоритный кластер, автопилот заправщика (`RefuelerAutopilot`), скоупированный IoC (`ScopedRuleContainer`, `HotSwapProxyRuleScope`), `DynamicAdapterGenerator`, `BridgeBattleCommand`, `TransactionalBattleCommand<T>` | `SpaceBattle.Contracts`, `SpaceBattle.BattleCore` (кроме `Session` и `Execution`) |
| `src/SpaceBattle.Tournament` | Турнирный контекст: профили игроков, расчёт рейтинга Elo, защита от накрутки (anti-win-trading), лидерборд `Top-100`, деактивация игроков, закрытие сезона, deadlock-free прокси (`OrderedLockProfileRepositoryProxy`, `DeadlockFreeLeaderboardProxy`) и экспорт аналитики | `SpaceBattle.Contracts` |
| `src/SpaceBattle.App` | Composition Root, `InMemoryIntegrationEventBus`, шлюз `BattleEndpointGateway` с rate limiting, ИИ-боты, консольный 2D-визуализатор, веб-консоль (HTTP + SSE + WebSocket `/ws`) и демонстрационные сценарии | Все 4 модуля |

Ключевые инженерные решения зафиксированы в [docs/adr/](docs/adr/), а схема доменных событий находится в [docs/domain/event-storming.pdf](docs/domain/event-storming.pdf).

## Структура репозитория

```text
space-battle/
├── .github/workflows/          # CI-пайплайн сборки, тестов и проверки покрытия
├── docs/
│   ├── adr/                    # Architectural Decision Records (ADR-0001..0005)
│   └── domain/                 # Event Storming схема
├── scripts/                    # Скрипты запуска тестов и проверки 100% покрытия (cmd / sh)
├── src/
│   ├── SpaceBattle.Contracts/
│   ├── SpaceBattle.BattleCore/
│   ├── SpaceBattle.Rules/
│   ├── SpaceBattle.Tournament/
│   └── SpaceBattle.App/
├── tests/
│   ├── SpaceBattle.Architecture.Tests/
│   ├── SpaceBattle.BattleCore.Tests/
│   ├── SpaceBattle.Contracts.Tests/
│   ├── SpaceBattle.Rules.Tests/
│   └── SpaceBattle.Tournament.Tests/
├── Directory.Build.props       # Общие параметры сборки (.NET 10, Nullable, WarningsAsErrors)
├── Directory.Packages.props    # Central Package Management (CPM)
├── global.json                 # Фиксация версии .NET SDK
└── SpaceBattle.slnx            # Файл решения
```

## Требования

- `.NET SDK 10.0.200+` (см. `global.json`).
- Для кроссплатформенного скрипта `scripts/coverage.sh` – `bash` и `python3`; для `scripts/coverage.cmd` – Windows PowerShell.

## Сборка, тесты и проверка покрытия

```bash
# Восстановление и сборка в Release (WarningsAsErrors + CodeStyle)
dotnet build SpaceBattle.slnx --configuration Release

# Запуск всех тестов
dotnet test SpaceBattle.slnx --configuration Release --no-build
```

Скрипты покрытия запускают тесты в `Release`, объединяют отчёт Coverlet и проверяют порог **100% Line & Branch Coverage** по всем доменным и контрактным модулям (`Contracts`, `BattleCore`, `Rules`, `Tournament`):

```cmd
:: Windows – всё решение или отдельный модуль
scripts\coverage.cmd
scripts\coverage.cmd BattleCore
```

```bash
# Linux / macOS – всё решение или отдельный модуль
./scripts/coverage.sh
./scripts/coverage.sh BattleCore
```

## Запуск приложения и режимы работы

Интерактивное меню сценариев (пункты `1–7`):

```bash
dotnet run --project src/SpaceBattle.App --configuration Release
```

Доступные CLI-флаги:

| Флаг | Описание |
|---|---|
| `--auto` / `--demo` | Неинтерактивный прогон сценариев (живой бой с переносом потока, OCP-сравнение, мини-турнир, JSON-снимок и детерминированное восстановление) |
| `--play` / `--console` | Интерактивная консольная дуэль «Человек против ИИ» |
| `--web [port]` | Локальный HTTP / SSE / WebSocket (`/ws` API; встроенный UI работает через SSE `/api/stream` + HTTP) сервер с 60 FPS HTML5 Canvas-ареной, панелью правил, турнирным интерфейсом и управлением воркерами (по умолчанию порт `5080`) |
| `--bench` | Синтетический нагрузочный бенчмарк `BattleEndpointGateway` (`1` воркер против `3` воркеров) |
| `--two-process-demo` | Демонстрация переноса активного боя между двумя отдельными процессами ОС через JSON-снимок с проверкой битовой идентичности |
| `--export-snapshot <path> [seed] [splitTick] [maxTicks]` | Экспорт снимка боя в JSON-файл |
| `--import-snapshot <path>` | Восстановление боя из JSON-снимка и проверка воспроизводимости |

## Документация

- [ADR-0001: Модульный монолит и границы ограниченных контекстов](docs/adr/0001-modular-monolith-and-bounded-contexts.md)
- [ADR-0002: Расширяемость через RuleBus и разрешение конфликтов HS-6, HS-7, HS-9](docs/adr/0002-rulebus-ocp-plugins-and-conflict-resolution.md)
- [ADR-0003: Deadlock-Free прокси синхронизации (HS-8, HS-10, HS-11)](docs/adr/0003-deadlock-free-synchronization-proxies.md)
- [ADR-0004: Thread Confinement, автомат воркера, миграция сессий и JSON-снимок](docs/adr/0004-thread-confinement-and-live-session-migration.md)
- [ADR-0005: Матрица архитектурных паттернов и принципов SOLID](docs/adr/0005-gof-solid-defense-matrix.md)
