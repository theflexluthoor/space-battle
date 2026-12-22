# Space Battle – Пошаговый план реализации и журнал архитектурных отчётов

> **Назначение документа:** пошаговый план-каркас реализации доменной архитектуры проекта **Space Battle** на **C# / .NET 10** в соответствии с доской [event-storming.pdf](domain/event-storming.pdf) ([исходник Unidraw](domain/event-storming.unidraw)).  
> После выполнения каждого шага раздел **«Отчёт по реализации (для защиты)»** заполняется фактическими ссылками на код, обоснованием применённых паттернов проектирования, принципов SOLID и способов закрытия инженерных рисков (Hot Spots).

---

## 1. Границы проекта и архитектурная модель

В рамках проектной работы реализуются **3 ключевых Bounded Contexts**:

| Контекст | Проект | Потоки Event Storming | Ключевые Hot Spots |
|---|---|---|---|
| **Контекст 3:** Ядро симуляции и космическая физика | `SpaceBattle.BattleCore` | `3.1`–`3.12` | `HS-6`, `HS-7` |
| **Контекст 4:** Модуль правил, ресурсов и среды (In-Memory) | `SpaceBattle.Rules` | `4.1`–`4.7` | `HS-8`, `HS-9` |
| **Контекст 5:** Турниры, рейтинг и лидерборд | `SpaceBattle.Tournament` | `5.1`–`5.4` | `HS-10`, `HS-11` |
| Интеграционные контракты (межконтекстный обмен) | `SpaceBattle.Contracts` | Связь `3 → 5` | – |
| Composition Root и демо-раннер | `SpaceBattle.App` | Заглушки `1, 2, 6` | – |
| Архитектурные и модульные тесты | `tests/*.Tests` | Все инварианты | Все `HS-6`–`HS-11` |

### Границы с нереализуемыми контекстами (Ports & Adapters)
- **Контекст 1 (Bot Admission / gVisor):** закрыт портом источника команд `IBotCommandSource` и детерминированными in-memory ботами в `SpaceBattle.App` / тестах.
- **Контекст 2 (Matchmaking / Redis):** закрыт DTO-конфигурацией запуска боя (`BattleSetup` / `BattleSessionConfig`) и портом `IActiveBattleChecker` для проверки активного боя при деактивации профиля.
- **Контекст 6 (Spectator / WebGL / S3):** закрыт публикацией доменных событий / read-моделей тика и простым консольным наблюдателем в `SpaceBattle.App`.
- **Внешние хранилища (`ClickHouse`, БД):** закрыты интерфейсами репозиториев и экспортёров с `InMemory`-адаптерами.

---

## 2. Инженерные стандарты (Enterprise C# / .NET 10)

На каждом шаге соблюдаются единые правила качества:
- **Компиляция и статанализ:** `net10.0`, `Nullable=enable`, `AnalysisLevel=latest-recommended`, `TreatWarningsAsErrors=true` (заданы в `Directory.Build.props`), централизованные версии пакетов в `Directory.Packages.props`.
- **Принципы SOLID и DDD:**
  - **SRP:** каждый агрегат, интерцептор, доменный сервис и политика отвечают за одну зону ответственности.
  - **OCP:** новые правила среды и ресурсов подключаются через `RuleBus` и интерфейсы интерцепторов без модификации `BattleCore`.
  - **LSP:** любые реализации стратегий (урон, победа, рейтинг, выбор цели заправщика) строго соблюдают контракты базовых интерфейсов.
  - **ISP:** узкие интерфейсы портов (`IBotCommandSource`, `IBattleActionInterceptor`, `ITickPhaseHook`, `IRatingCalculator`, `IAnalyticsExporter`).
  - **DIP:** доменные контексты зависят от абстракций, а не от инфраструктуры; `Rules` зависит от абстракций `BattleCore`, `Tournament` изолирован от `BattleCore` через `Contracts`.
- **Чистый домен, математическая точность и детерминизм:**
  - Инварианты защищены внутри агрегатов и Value Objects (`readonly record struct`); нет публичных «анемичных» сеттеров, нарушающих бизнес-правила.
  - Предсказуемые бизнес-отказы (нехватка топлива, пустой БК, запрет деактивации) возвращаются через типизированные результаты (`DomainResult` / доменные события), а не через исключения.
  - В домене запрещены `DateTime.Now` и `Random.Shared` – используются `TimeProvider` и детерминированный генератор с явным `seed` (`IRandomSource`).
  - **Точная дискретная геометрия (по курсу ООАиП):** угол курса хранится как рациональная дробь `Direction / DirectionsNumber` в кольце вычетов `Z_N` (изоморфизм, нулевое накопление ошибки округления); корабль хранит дискретный угол и скалярный модуль скорости, а вектор скорости пересчитывается заново на каждом шаге (погрешность `O(1)`, не накапливается при поворотах).
  - **Отказ от ручных `switch`/`if`-лесенок по типам:** полиморфное поведение выражается через виртуальную диспетчеризацию (`IBattleCommand.Execute`, узкие интерфейсы, стратегии), что одновременно защищает OCP и эффективнее по производительности.
  - **Строгий LSP и разделение интерфейсов поведения:** `IMovable` и `IRotatable` не наследуют друг от друга (ракета движется, но не вращается); паттерн `Composite` не применяется к сборке `SpaceShip`; в общем интерфейсе паттерна `Builder` не объявляется `Build()` / `GetResult()`.
  - **JSON-сериализуемость доменного состояния:** Value Objects, агрегаты и команды проектируются как чистые сериализуемые модели без скрытых несериализуемых инфраструктурных ссылок (задел под JSON-снимок и миграцию игр).
  - **Запрет классического GoF Singleton:** никаких статических `.Instance` и глобального мутабельного состояния; управление временем жизни зависимостей выполняется исключительно через DI / стратегии IoC-контейнера со скоупами.
  - **Потокобезопасность без дедлоков:** доменные агрегаты и внутренние очереди игр остаются однопоточными (SRP, экономия объектов ядра ОС), а конкурентный доступ и перенос между потоками инкапсулируются в Deadlock-Free Proxy и воркеры с очередью команд (Thread Confinement).
- **Процесс и артефакты разработки с ИИ:** 1 шаг = 1 атомарный коммит по **Conventional Commits** с приоритетом добавления новых файлов над правкой старых (контроль OCP по Git-диффам), зелёными `dotnet build`, `dotnet test`, строгим правилом **100% Line & Branch Coverage** (`scripts/coverage.cmd` / `scripts/coverage.sh`), актуальным `AGENTS.md` и журналом решений в этом документе и `docs/adr/`.

---

## 3. Сводная дорожная карта

| Шаг | Статус | Фаза | Краткое название | Потоки / Hot Spots | Ключевые паттерны |
|---:|:---:|---|---|---|---|
| **01** | `[x]` | Фундамент | Контракты обмена и базовые примитивы | Связь `3 → 5` | Strongly Typed ID, Result Pattern, Pub-Sub |
| **02** | `[x]` | Фундамент | Архитектурные фитнес-тесты границ | Все границы | Fitness Functions, Dependency Rule |
| **03** | `[x]` | Контекст 3 | Математика, каталоги кораблей и оружия | `3.7`, `3.8` | Value Object, Factory Method, Catalog |
| **04** | `[x]` | Контекст 3 | Корабль, ракета, флотилия и команды | `3.2`–`3.4`, `3.10` | Aggregate Root, Builder, Command, Port |
| **05** | `[x]` | Контекст 3 | CCD-коллизии, урон, сенсоры, победа | `3.5`, `3.9`, `3.11`, `3.12`, `HS-7` | Domain Service, Strategy, Policy |
| **06** | `[x]` | Контекст 3 | Порты интерцепторов и цикл `BattleSession` | `3.1`, `3.6`, `HS-6` | Pipeline, Interceptor, Domain Events, DIP/OCP |
| **07** | `[x]` | Контекст 3 | Комплексные тесты ядра и детерминизма | `3.1`–`3.12`, `HS-6`, `HS-7` | Test Data Builder, Deterministic Replay |
| **08** | `[x]` | Контекст 4 | Шина правил `RuleBus` и порядок плагинов | `4.7`, `HS-9` | Chain of Responsibility, Registry, Builder |
| **09** | `[x]` | Контекст 4 | Интерцепторы топлива и боекомплекта | `4.1`, `4.2`, `4.3` | Interceptor, Guard, Null Object |
| **10** | `[x]` | Контекст 4 | Среда боя: метеоритный кластер | `4.4`, `4.5` | Plugin/Hook, Factory, Strategy |
| **11** | `[x]` | Контекст 4 | Корабль-заправщик и защита от Deadlock | `4.6`, `HS-8` | State (FSM), Strategy, Mediator |
| **12** | `[x]` | Контекст 5 | Профиль, рейтинг, идемпотентность, AB-BA Proxy | `5.1`, `5.3`, `HS-10` | Strategy, Idempotent Receiver, Synchronization Proxy |
| **13** | `[x]` | Контекст 5 | Лидерборд, Deadlock-Free Proxy, закрытие сезона | `5.2`, `5.4`, `HS-11` | Synchronization Proxy, CQRS Snapshot, Memento |
| **14** | `[x]` | Рантайм | Воркеры потоков и перенос игры на другой поток | Потоковая миграция | Active Object Proxy, State (MoveTo/Stop), Command |
| **15** | `[x]` | Интеграция | Composition Root, живая 2D-демо, турнир и ADR | Сквозной сценарий | Composition Root, DI, Adapter, Facade |

---

## 4. Пошаговый план реализации

---

### Фаза 0. Архитектурный фундамент, контракты и тесты границ

#### Шаг 1. Интеграционные контракты и базовые примитивы (`SpaceBattle.Contracts`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** межконтекстный контракт `BattleCore (3) → Tournament (5)`, базовые примитивы событий и результатов.
- **Проекты:** `SpaceBattle.Contracts`, `tests/SpaceBattle.Contracts.Tests`.
- **Что реализуется:**
  - Сильно типизированные идентификаторы (`readonly record struct`): `SessionId`, `PlayerId`, `FleetId`, `ShipId`, `MissileId`, `SeasonId`, `RuleId`.
  - Базовые маркерные интерфейсы событий: `IDomainEvent`, `IIntegrationEvent`.
  - Контракты межконтекстной шины: `IIntegrationEventPublisher`, `IIntegrationEventConsumer<TEvent>`.
  - Интеграционное событие `BattleSessionCompletedEvent` (`SessionId`, участники, исход – победитель или ничья, признак рейтингового матча, длительность в тактах, `CompletedAtUtc`).
  - Унифицированный тип бизнес-результата `DomainResult` / `DomainResult<T>` и `DomainError` (разделение ожидаемых доменных отказов и системных исключений).
  - Удаление шаблонного `src/SpaceBattle.Contracts/Class1.cs`.
- **Принципы и паттерны:** **Strongly Typed ID** (защита от перепутывания `Guid`/`string`), **Result Pattern**, **Integration Event (Pub-Sub)**, **ISP**, **DIP**.
- **Критерий приёмки:** `dotnet build` без предупреждений; контракты иммутабельны (`record` / `readonly record struct`) и не имеют внешних зависимостей.
- **Рекомендуемый коммит:** `feat(contracts): add strongly typed ids, result pattern and integration events`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 1</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Contracts/Identifiers/`: `SessionId.cs`, `PlayerId.cs`, `FleetId.cs`, `ShipId.cs`, `MissileId.cs`, `SeasonId.cs`, `RuleId.cs` (удалён шаблонный `Class1.cs`).
  - `src/SpaceBattle.Contracts/Results/`: `DomainError.cs`, `DomainResult.cs`, `DomainResultOfT.cs`.
  - `src/SpaceBattle.Contracts/Events/`: `IDomainEvent.cs`, `IIntegrationEvent.cs`, `IIntegrationEventPublisher.cs`, `IIntegrationEventConsumer.cs`, `BattleOutcome.cs`, `BattleSessionCompletedEvent.cs`.
  - `tests/SpaceBattle.Contracts.Tests/`: добавлен тестовый проект (подключён в `SpaceBattle.slnx`) с наборами `IdentifiersTests`, `DomainResultTests`, `BattleSessionCompletedEventTests`.
- **Применённые паттерны и принципы SOLID:**
  - **Strongly Typed ID (`readonly record struct`):** вместо «сырых» `Guid` и `string` каждый идентификатор – отдельный неизменяемый тип значения с `IComparable<T>` и операторами сравнения. Исключает ошибки вида «передал `FleetId` вместо `PlayerId`» на этапе компиляции и даёт детерминированную сортировку (задел под `HS-6`, `HS-8`, `HS-9`, `HS-11`).
  - **Result Pattern (`DomainResult`, `DomainResult<T>`, `DomainError`):** ожидаемые бизнес-отказы (нехватка топлива, пустой БК, запрет деактивации) передаются явно как значения с методами `Map`, `Bind`, `Match` и атрибутами `[MemberNotNullWhen]`, без использования исключений для управления потоком. Фабрики `Success<T>` / `Failure<T>` вынесены в не-generic `DomainResult` (соблюдение правила статанализа `CA1000`).
  - **Static Factory Method (`BattleSessionCompletedEvent.CreateVictory` / `CreateDraw`):** закрытый конструктор и две фабрики делают невозможным создание невалидного состояния события (победа без `WinnerId`, победитель вне участников, ничья с победителем или матч игрока с самим собой).
  - **ISP и DIP (`IIntegrationEventPublisher`, `IIntegrationEventConsumer<in TEvent>`):** узкие контракты публикации и контравариантной обработки позволяют `BattleCore` публиковать `BattleSessionCompletedEvent`, а `Tournament` – обрабатывать его без прямой зависимости друг от друга и без привязки к конкретной шине (in-memory, RabbitMQ, Kafka).
- **Закрытые инварианты / риски:**
  - Запрет пустых идентификаторов и пустых кодов ошибок на границе создания (`From`, `Parse`, `Create`).
  - Автоматическая нормализация времени событий к UTC (`ToUniversalTime()`).
  - Предусмотрены поля `SessionId` (идемпотентность пересчёта рейтинга в Контексте 5) и `TotalTicks` (детекция фиктивных коротких матчей в `HS-10`).
- **Тезисы для защиты:**
  - *Почему `SpaceBattle.Contracts` вынесен отдельно?* Чтобы Контекст 3 (`BattleCore`) и Контекст 5 (`Tournament`) общались только через стабильный иммутабельный контракт, а компилятор физически запрещал утечку доменных сущностей (`SpaceShip`, `MissileEntity`) в рейтинговую подсистему.
  - *Почему `Result Pattern`, а не исключения?* Исключения сигнализируют о баге или сбое среды; бизнес-блокировка манёвра из-за отсутствия топлива – штатный сценарий домена, который быстрее, чище и безопаснее выражать через `DomainResult` (и это же поддерживает LSP в цепочке интерцепторов).

</details>

---

#### Шаг 2. Автоматические архитектурные тесты (`SpaceBattle.Architecture.Tests`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** границы всех 3 реализуемых Bounded Contexts и направление зависимостей.
- **Проекты:** `Directory.Packages.props`, `tests/SpaceBattle.Architecture.Tests`.
- **Что реализуется:**
  - Подключение библиотеки архитектурного тестирования (`NetArchTest.Rules` или проверка графа ссылок и типов сборок).
  - Автоматические проверки (Fitness Functions):
    - `SpaceBattle.Contracts` не ссылается на `BattleCore`, `Rules`, `Tournament`, `App`.
    - `SpaceBattle.BattleCore` не ссылается на `Rules`, `Tournament`, `App` (гарантия OCP/DIP).
    - `SpaceBattle.Tournament` не ссылается на `BattleCore`, `Rules`, `App` (физическая изоляция Контекста 5).
    - `SpaceBattle.Rules` не ссылается на `Tournament`, `App`.
    - Все типы, реализующие `IDomainEvent` и `IIntegrationEvent`, являются `sealed` (или иммутабельными записями).
  - Удаление шаблонного `UnitTest1.cs` в `SpaceBattle.Architecture.Tests`.
- **Принципы и паттерны:** **Architectural Fitness Functions**, **Bounded Context Isolation**, **Dependency Rule**.
- **Критерий приёмки:** все архитектурные тесты проходят и падают при искусственном добавлении запрещённой ссылки между проектами.
- **Рекомендуемый коммит:** `test(arch): add bounded context dependency and domain convention tests`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 2</strong></summary>

- **Созданные/изменённые файлы:**
  - `Directory.Packages.props` и `tests/SpaceBattle.Architecture.Tests/SpaceBattle.Architecture.Tests.csproj`: подключён пакет `NetArchTest.Rules` `1.3.2` через Central Package Management.
  - `tests/SpaceBattle.Architecture.Tests/SolutionAssemblies.cs`: централизованный реестр загружаемых сборок (`Assembly.Load` без привязки к шаблонным `Class1.cs`, что защищает тесты от поломки при замене шаблонов реальным кодом).
  - `tests/SpaceBattle.Architecture.Tests/BoundedContextDependencyTests.cs`: автоматические проверки границ всех 4 сборок (`Contracts`, `BattleCore`, `Rules`, `Tournament`) на двух уровнях – ссылок сборки (`GetReferencedAssemblies()`) и IL-зависимостей типов (`NetArchTest.Rules`), плюс запрет зависимости доменов от `System.Console`.
  - `tests/SpaceBattle.Architecture.Tests/DomainConventionsTests.cs`: проверки DDD-инвариантов и требований курса (`sealed` + суффикс `Event` + отсутствие мутабельных сеттеров у событий, `readonly struct` + `IComparable<T>` у идентификаторов, **автоматический запрет классического GoF Singleton** и мутабельных `static`-полей, именование интерфейсов на `I`).
  - Удалён шаблонный `tests/SpaceBattle.Architecture.Tests/UnitTest1.cs`.
- **Применённые паттерны и принципы SOLID:**
  - **Architectural Fitness Functions (Эволюционная архитектура):** архитектурные ограничения переведены из текстовых договорённостей в исполняемые автотесты, которые запускаются в GitHub Actions CI на каждом коммите.
  - **Dependency Rule / DIP и OCP:** тест `BattleCore_ShouldNotDependOnRulesTournamentOrHost` программно доказывает, что Контекст 3 закрыт для модификации со стороны плагинов Контекста 4 и не зависит от Контекста 5; тест `Tournament_ShouldNotDependOnBattleCoreRulesOrHost` гарантирует физическую изоляцию Контекста 5.
  - **SRP (изоляция UI от домена):** тест `DomainAndContractAssemblies_ShouldNotDependOnSystemConsole` не позволяет «протащить» консольный вывод в ядро или правила (вся будущая 2D-демо останется строго в `SpaceBattle.App`).
  - **Автоматический контроль запрета GoF Singleton:** тесты `DomainAndContractClasses_ShouldNotImplementClassicGoFSingleton` и `DomainAndContractAssemblies_ShouldNotContainMutableStaticFields` гарантируют отсутствие глобального разделяемого состояния, что критично для детерминизма (`HS-6`, `HS-9`) и многопоточности (`HS-11`, миграция потоков).
- **Закрытые инварианты / риски:**
  - Защита от деградации архитектуры (architectural drift) при дальнейшей разработке всех оставшихся 13 шагов.
  - Двухуровневая проверка ссылок: `GetReferencedAssemblies()` ловит даже «пустую» запрещённую `<ProjectReference>`, а `NetArchTest.Rules` ловит использование запрещённых типов в IL.
- **Тезисы для защиты:**
  - *Как вы доказываете, что границы Bounded Contexts и запрет Singleton действительно соблюдаются во всём проекте?* Не словами, а автоматическими архитектурными фитнес-функциями в `SpaceBattle.Architecture.Tests`, которые валят сборку и CI при любой попытке нарушить направление зависимостей, добавить GoF Singleton, мутабельное статическое поле или вызов `Console` в доменный проект.

</details>

---

### Фаза 1. Контекст 3 – Ядро симуляции и космическая физика (`SpaceBattle.BattleCore`)

#### Шаг 3. Математическое ядро, каталоги классов кораблей и оружия (`SpaceBattle.BattleCore`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `3.7` (Регистрация класса корабля), `3.8` (Регистрация типа оружия); инвариант дискретных углов курса.
- **Проекты:** `SpaceBattle.BattleCore`, `tests/SpaceBattle.BattleCore.Tests`.
- **Что реализуется:**
  - Value Objects (`readonly record struct`, JSON-совместимые):
    - `Vector2D` (операции сложения, вычитания, масштабирования, скалярного произведения, дистанции, валидация конечности координат);
    - `DiscreteAngle` (рациональная дробь `Direction / DirectionsNumber` в кольце вычетов `Z_N`, `N >= 2`, нормализация по модулю, поворот `RotationDirection` CW/CCW на `steps`, вычисление единичного вектора и вектора скорости `ToVelocityVector(speed)` без накопления погрешности округления);
    - `SectorBounds` (прямоугольные границы арены, проверка принадлежности точки и хитбокса-окружности);
    - `HitPoints` + `DamageAbsorptionResult` (неотрицательный запас прочности/щитов `0 <= Current <= Maximum`, иммутабельный расчёт поглощения и остатка урона).
  - Детерминированная абстракция случайности `IRandomSource` и реализация `SeededRandomSource`.
  - Сильно типизированные идентификаторы каталогов внутри `BattleCore`: `ShipClassId`, `WeaponTypeId` (`readonly record struct : IComparable<T>`).
  - Агрегаты/спецификации и каталоги (с инъекцией `TimeProvider` и событиями с суффиксом `Event` согласно `DomainConventionsTests`):
    - `ShipClass` (ТТХ: корпус, щиты, скалярная скорость, радиус хитбокса, базовая ёмкость топлива/БК, статус `PublicationStatus.Draft`/`Published`, валидация ТТХ через `DomainResult`);
    - `ShipClassCatalog` (регистрация, публикация и политика `RegisterAndPublish`, доменные события `ShipClassRegisteredEvent`, `ShipClassPublishedEvent`);
    - `WeaponType` и `WeaponCatalog` (урон, скорость ракеты, радиус поражения, перезарядка, статус `Draft`/`Published`, валидация ТТХ, события `WeaponTypeRegisteredEvent`, `WeaponTypePublishedEvent`).
  - Удаление шаблонного `src/SpaceBattle.BattleCore/Class1.cs` и unit-тесты валидации ТТХ, граничных значений, дискретной арифметики углов и детерминизма со **100% Line & Branch Coverage**.
- **Принципы и паттерны:** **Value Object**, **Static Factory Method** (`Create` с возвратом `DomainResult`), **Catalog / Repository**, **SRP**, **Immutability**, **Discrete Modular Arithmetic ($\mathbb{Z}_n$)**.
- **Критерий приёмки:** невозможно создать `ShipClass`/`WeaponType` с невалидными ТТХ (отрицательный корпус, нулевая скорость ракеты и т.д.); углы всегда нормализованы в `Z_N` без накопления ошибки округления; 100% покрытие и зелёные архитектурные тесты.
- **Рекомендуемый коммит:** `feat(core): add math value objects, ship class and weapon catalogs`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 3</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.BattleCore/Primitives/`: `Vector2D.cs`, `RotationDirection.cs`, `DiscreteAngle.cs`, `SectorBounds.cs`, `HitPoints.cs`, `DamageAbsorptionResult.cs` (удалён шаблонный `Class1.cs`).
  - `src/SpaceBattle.BattleCore/Randomness/`: `IRandomSource.cs`, `SeededRandomSource.cs`.
  - `src/SpaceBattle.BattleCore/Catalogs/`: `PublicationStatus.cs`, `ShipClassId.cs`, `WeaponTypeId.cs`, `ShipClass.cs`, `WeaponType.cs`, `ShipClassRegisteredEvent.cs`, `ShipClassPublishedEvent.cs`, `WeaponTypeRegisteredEvent.cs`, `WeaponTypePublishedEvent.cs`, `ShipClassCatalog.cs`, `WeaponCatalog.cs`.
  - `tests/SpaceBattle.BattleCore.Tests/`: `FixedTimeProvider.cs`, `PrimitivesTests.cs`, `SeededRandomSourceTests.cs`, `CatalogsTests.cs` (удалён шаблонный `UnitTest1.cs`).
- **Применённые паттерны и принципы SOLID:**
  - **Value Object (`readonly record struct`):** `Vector2D`, `DiscreteAngle`, `SectorBounds`, `HitPoints`, `DamageAbsorptionResult`, `ShipClassId`, `WeaponTypeId` – полностью неизменяемы, легко сериализуются в JSON и защищают свои инварианты на границе создания.
  - **Static Factory Method + Result Pattern:** фабрики `Create` возвращают `DomainResult<T>`, отделяя ожидаемые бизнес-отказы (невалидные ТТХ, неинициализированный угол, дубликат в каталоге) от исключений.
  - **Catalog / Repository (`ShipClassCatalog`, `WeaponCatalog`):** инкапсулируют жизненный цикл спецификаций (`Draft → Published`), политику автопубликации `RegisterAndPublish` (Потоки `3.7` и `3.8`), каноническую сортировку по ID и запись доменных событий (`*Event`) через внедрённый `TimeProvider` (DIP).
  - **DIP + Детерминизм (`IRandomSource` / `SeededRandomSource`, `TimeProvider`):** в домене полностью исключены `Random.Shared` и `DateTime.Now`.
- **Закрытые инварианты / риски:**
  - **Нулевое накопление ошибки округления (`LEC02`, `LEC03`, `PRAC02`):** `DiscreteAngle` хранит угол как рациональную дробь `Direction / DirectionsNumber` в кольце вычетов `Z_N` (изоморфизм) и заново вычисляет вектор скорости `ToVelocityVector(speed)` из угла и скалярной скорости; проверено тестом на `10 000` последовательных поворотов.
  - Запрет создания `ShipClass`/`WeaponType` с некорректными ТТХ (неположительный корпус/урон/скорость/радиус, отрицательные щиты/топливо/БК/перезарядка, `NaN`/`Infinity`) и повторной публикации/регистрации.
  - **100% Line, Branch & Method Coverage** по `SpaceBattle.BattleCore`, 0 предупреждений в `Release` и зелёные архитектурные тесты `SpaceBattle.Architecture.Tests`.
- **Тезисы для защиты:**
  - *Почему угол хранится как `Direction / DirectionsNumber`, а не `float` и не поворачиваемый вектор скорости?* Отображение `R → float` не является морфизмом, из-за чего за тысячи поворотов копится погрешность; поворот целочисленного вектора скорости разрушает модуль скорости за 2 шага (`(2,0) → (1,1) → (0,1)`). Кольцо вычетов `Z_N` даёт изоморфизм без дрейфа и постоянную погрешность `O(1)` при пересчёте вектора из угла и модуля скорости.
  - *Почему `ShipClassId` и `WeaponTypeId` размещены в `BattleCore`, а не в `Contracts`?* Чтобы не засорять межконтекстный контракт `BattleCore → Tournament` внутренними сущностями каталогов Контекста 3 (сохранение границ Bounded Contexts).

</details>

---

#### Шаг 4. Агрегаты корабля, ракеты, флотилии, расстановка и команды (`SpaceBattle.BattleCore`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `3.2` (Перемещение корабля), `3.3` (Поворот корабля CW/CCW), `3.4` (Пуск и движение ракеты), `3.10` (Компоновка и расстановка флотилии), задел под `3.6` (`FleetAggregate` / `FleetDestroyedEvent`).
- **Проекты:** `SpaceBattle.BattleCore`, `tests/SpaceBattle.BattleCore.Tests`.
- **Что реализуется:**
  - Независимые узкие интерфейсы поведения (ISP/LSP): `IMovable`, `IRotatable` (не наследуют друг от друга; ракета реализует только `IMovable`, корабль – оба).
  - Агрегат `SpaceShip : IMovable, IRotatable` (позиция, дискретный курс `DiscreteAngle`, скалярная скорость из `ShipClass` с пересчётом `Velocity` на каждом шаге без накопления погрешности, текущие щиты/корпус `HitPoints`, статус `Alive`/`Destroyed`, методы `MoveStraight()`, `Rotate(RotationDirection, int)`, `ApplyDamage(...)`, `LaunchMissile(...)`, доменные события `ShipMovedEvent`, `ShipRotatedEvent`, `ShipDamagedEvent`, `ShipDestroyedEvent`, `MissileLaunchedEvent`; без паттерна `Composite`).
  - Агрегат `MissileEntity : IMovable` (позиция, постоянный вектор скорости, владелец `FleetId`/`ShipId`, `WeaponType`, шаг `Advance()` / `Advance(SectorBounds)`, деактивация `Deactivate(MissileDeactivationReason)` при выходе за границы сектора или попадании, события `MissileMovedEvent`, `MissileDeactivatedEvent`).
  - Агрегат `FleetAggregate` (принадлежность `PlayerId` и `FleetId`, канонически упорядоченная коллекция кораблей, проверка живых кораблей, детерминированное событие `FleetDestroyedEvent`).
  - Агрегат `FleetComposition` + интерфейс `IFleetCompositionBuilder` (без `Build()` в интерфейсе по правилу Builder/LSP) + `FleetCompositionBuilder`: пошаговая сборка флотилии и валидация инварианта готовности (минимум 1 корабль, все корабли из опубликованных классов, уникальные `ShipId`, в пределах `SectorBounds` с учётом радиуса хитбокса, без наложения хитбоксов) + межфлотильная проверка готовности арены `ValidateArenaReadiness`.
  - Полиморфная сериализуемая иерархия команд (`IBattleCommand` с методом `Execute(IBattleCommandContext)` – **без `switch` по типам команд!**): `MoveShipCommand`, `RotateShipCommand`, `LaunchMissileCommand`, `NullBattleCommand` (Null Object, задел под `O(1)` остановку `BridgeCommand`), `MacroBattleCommand` (композиция команд).
  - Порт `IBotCommandSource` и иммутабельные снимки телеметрии (`BotDecisionContext`, `ShipTelemetry`, `MissileTelemetry`) – граница с Контекстом 1 без утечки мутабельных агрегатов ботам.
  - Unit-тесты на движение, поворот, пуск/деактивацию ракеты, команды/макрокоманду, защиту уничтоженного корабля и все нарушения инвариантов расстановки со **100% Line & Branch Coverage**.
- **Принципы и паттерны:** **Aggregate Root**, **Builder** (интерфейс без `Build()` + валидирующий строитель), **Command** + **MacroCommand** + **Null Object**, **Port / Adapter** (`IBotCommandSource`), **ISP/LSP/OCP**, **Encapsulation**.
- **Критерий приёмки:** все инварианты `SpaceShip`, `MissileEntity`, `FleetAggregate`, `FleetComposition` и команд покрыты unit-тестами на 100%; уничтоженный корабль не может двигаться, поворачиваться или стрелять; нулевые предупреждения и зелёные архитектурные тесты.
- **Рекомендуемый коммит:** `feat(core): add ship, missile, fleet aggregates and command model`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 4</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.BattleCore/Abstractions/`: `IMovable.cs`, `IRotatable.cs`, `IBattleCommandContext.cs`, `IBattleCommand.cs`, `ShipTelemetry.cs`, `MissileTelemetry.cs`, `BotDecisionContext.cs`, `IBotCommandSource.cs`.
  - `src/SpaceBattle.BattleCore/Entities/`: `ShipStatus.cs`, `MissileDeactivationReason.cs`, `ShipMovedEvent.cs`, `ShipRotatedEvent.cs`, `ShipDamagedEvent.cs`, `ShipDestroyedEvent.cs`, `MissileLaunchedEvent.cs`, `MissileMovedEvent.cs`, `MissileDeactivatedEvent.cs`, `FleetDestroyedEvent.cs`, `MissileEntity.cs`, `SpaceShip.cs`, `FleetAggregate.cs`, `ShipPlacement.cs`, `IFleetCompositionBuilder.cs`, `FleetComposition.cs`, `FleetCompositionBuilder.cs`.
  - `src/SpaceBattle.BattleCore/Commands/`: `MoveShipCommand.cs`, `RotateShipCommand.cs`, `LaunchMissileCommand.cs`, `NullBattleCommand.cs`, `MacroBattleCommand.cs`.
  - `tests/SpaceBattle.BattleCore.Tests/`: `SpaceShipAndMissileTests.cs`, `FleetAndCompositionTests.cs`, `CommandsAndBotSourceTests.cs`.
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл шага 3 не редактировался – вся новая функциональность добавлена новыми файлами.
- **Применённые паттерны и принципы SOLID:**
  - **ISP и строгий LSP (`IMovable`, `IRotatable`):** поведенческие интерфейсы разделены и не наследуют друг от друга; `SpaceShip` реализует оба, а `MissileEntity` – только `IMovable` (ракета летит прямолинейно и не вращается; проверено статически и тестом).
  - **Aggregate Root и Encapsulation (`SpaceShip`, `MissileEntity`, `FleetAggregate`):** состояние защищено закрытыми сеттерами и валидацией; `SpaceShip` хранит `DiscreteAngle` и скалярную `Speed`, заново вычисляя `Velocity` без накопления погрешности (`LEC03`, `PRAC02`), и не использует паттерн `Composite` (`LEC07`).
  - **Builder (`IFleetCompositionBuilder` + `FleetCompositionBuilder`):** пошаговая сборка `FleetComposition` с проверкой всех инвариантов Потока `3.10`; в интерфейсе `IFleetCompositionBuilder` намеренно отсутствует `Build()`/`GetResult()`, что сохраняет полиморфизм и возможность композиции билдеров (`PRAC05`, `LEC07`).
  - **Command + Null Object + Composite Command (`IBattleCommand` / `IBattleCommandContext`):** команды `MoveShipCommand`, `RotateShipCommand`, `LaunchMissileCommand`, `NullBattleCommand` и `MacroBattleCommand` исполняются полиморфно через `Execute(context)` без единого `switch` по типам команд (`LEC07`, `PRAC01`, `PRAC03`); содержат только сериализуемые данные.
  - **Ports & Adapters (`IBotCommandSource`, `BotDecisionContext`):** граница с Контекстом 1 передаёт ботам неизменяемые проекции `ShipTelemetry` / `MissileTelemetry`, исключая мутацию доменных агрегатов извне.
- **Закрытые инварианты / риски:**
  - Уничтоженный `SpaceShip` не может двигаться, поворачиваться, запускать ракеты и принимать повторный урон; координаты и курс не меняются.
  - `MissileEntity` автоматически деактивируется при выходе за `SectorBounds` (`OutOfBounds`) или попадании (`HitTarget`) и не может двигаться в неактивном состоянии.
  - `FleetAggregate` канонически сортирует корабли по `ShipId` и генерирует `FleetDestroyedEvent` ровно один раз при потере последнего живого корабля.
  - `FleetCompositionBuilder` и `FleetComposition.ValidateArenaReadiness` гарантируют: `>= 1` корабль, только опубликованные `ShipClass`, уникальные `ShipId`, хитбоксы полностью в пределах `SectorBounds` и отсутствие перекрытий внутри флотилии и между флотилиями.
  - **100% Line (`1649/1649`), Branch (`350/350`) & Method (`330/330`) Coverage** по `SpaceBattle.BattleCore`, 0 предупреждений в `Release`, все 11 архитектурных тестов зелёные.
- **Тезисы для защиты:**
  - *Почему `IBattleCommand` принимает `IBattleCommandContext`, а не разбирается через `switch` в `BattleSession`?* Ручной `switch` нарушает OCP при добавлении новых команд и проигрывает виртуальному вызову (`vtable`); полиморфный `Execute(context)` позволяет добавлять команды и композиции (`MacroBattleCommand`, `NullBattleCommand`, будущий `BridgeCommand`) без изменения обработчика.
  - *Почему `IMovable` и `IRotatable` не связаны наследованием?* По критерию замкнутости подкатегорий (LSP): ракета умеет двигаться, но не вращается, значит множества не вложены друг в друга.
  - *Почему `Build()` вынесен из `IFleetCompositionBuilder` в конкретный класс?* По правилу паттерна Builder типы результатов разных строителей несовместимы, а исключение `Build()` из интерфейса позволяет комбинировать несколько строителей в один проход по аналогии с `MacroCommand`.

</details>

---

#### Шаг 5. CCD-коллизии, модель урона, сенсоры и условия победы (`SpaceBattle.BattleCore`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `3.5` (Коллизии и попадание), `3.9` (Модель урона), `3.11` (Условия победы и ничья), `3.12` (Сенсоры и обзор); **Hot Spot `HS-7`** (туннелирование скоростных ракет).
- **Проекты:** `SpaceBattle.BattleCore`, `tests/SpaceBattle.BattleCore.Tests`.
- **Что реализуется:**
  - **CCD-детектор (`ICollisionDetector` / `ContinuousCollisionDetector`):** непрерывное обнаружение столкновений на интервале такта `t ∈ [0, 1]` (анализ относительного движения двух окружностей – swept circle intersection), полностью исключающее пролёт скоростной ракеты «сквозь» корабль (`HS-7`).
  - **Доменный сервис `IDamageModel` / `ShieldFirstDamageModel`:** реализация политики `ЕСЛИ Щит > 0 ТОГДА Поглотить щитом, остаток в корпус`, с конфигурацией модели урона (`DamageModelConfig`, событие `DamageModelConfigured`).
  - **Доменная политика `IVictoryConditionsPolicy` / `StandardVictoryConditionsPolicy`:** победа при 0 живых кораблей оппонента; если обе флотилии уничтожены на одном такте → **Ничья (`Draw`)**, а не победа; лимит максимального числа тактов → ничья по тайм-лимиту.
  - **Доменная политика `ISensorVisibilityPolicy` / `PeriodicSensorPolicy`:** профиль сенсоров (`SensorProfile`: радиус обзора, интервал обновления в тактах), пересчёт видимых объектов для каждой флотилии.
  - Unit-тесты: скоростная ракета с `V >> 2R` гарантированно перехватывается CCD; урон с частичным пробитием щита; одновременная гибель флотилий → `Draw`; обновление сенсоров строго по интервалу.
- **Принципы и паттерны:** **Domain Service**, **Strategy**, **Policy Object**, **OCP**, **LSP**, **SRP**.
- **Критерий приёмки:** `HS-7` доказательно закрыт математически и тестами; все три политики легко подменяются через интерфейсы.
- **Рекомендуемый коммит:** `feat(core): add CCD collision detector, damage model, sensors and victory policy`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 5</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.BattleCore/Physics/`: `SweptCircle.cs`, `CollisionResult.cs`, `ICollisionDetector.cs`, `ContinuousCollisionDetector.cs`, `CollisionEvents.cs` (`CollisionDetectedEvent`, `DirectHitRecordedEvent`).
  - `src/SpaceBattle.BattleCore/Damage/`: `DamageModelConfig.cs`, `DamageBreakdown.cs`, `DamageModelConfiguredEvent.cs`, `IDamageModel.cs`, `ShieldFirstDamageModel.cs`.
  - `src/SpaceBattle.BattleCore/Policies/`: `VictoryEvaluationStatus.cs`, `VictoryDrawReason.cs`, `BattleOutcomeEvaluation.cs`, `BattleOutcomeEvaluatedEvent.cs`, `IVictoryConditionsPolicy.cs`, `StandardVictoryConditionsPolicy.cs`, `SensorProfile.cs`, `SensorProfileConfiguredEvent.cs`, `FleetVisibilitySnapshot.cs`, `ISensorVisibilityPolicy.cs`, `PeriodicSensorPolicy.cs`.
  - `tests/SpaceBattle.BattleCore.Tests/`: `CollisionDetectorTests.cs`, `DamageModelTests.cs`, `VictoryConditionsTests.cs`, `SensorVisibilityTests.cs`.
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл шагов 3 и 4 не редактировался – вся функциональность добавлена строго новыми файлами.
- **Применённые паттерны и принципы SOLID:**
  - **Strategy / Policy Object (`ICollisionDetector`, `IDamageModel`, `IVictoryConditionsPolicy`, `ISensorVisibilityPolicy`):** все четыре вычисления выделены за узкие интерфейсы (**ISP**, **DIP**, **OCP**) и могут подменяться альтернативными стратегиями (например, бронебойная модель урона, захват точек для победы, альтернативный радар) без правки `BattleSession` и без `switch`-лесенок по типам.
  - **Domain Service (`ShieldFirstDamageModel`):** инкапсулирует бизнес-логику распределения урона между щитом и корпусом с настраиваемыми множителями и коэффициентом пробития (`DamageModelConfig`), состыкованную с готовым `SpaceShip.ApplyDamage(shieldDamage, hullDamage)` (Поток `3.9`).
  - **Value Object & Static Factory Method (`SweptCircle`, `CollisionResult`, `DamageModelConfig`, `DamageBreakdown`, `SensorProfile`, `BattleOutcomeEvaluation`):** JSON-сериализуемые неизменяемые типы, гарантирующие валидность инвариантов на границе создания и исключающие нелегальные комбинации состояний (например, `Victory` без `WinnerFleetId` или `Draw` с победителем).
  - **LSP и композиция без наследования (`SweptCircle`):** CCD-детектор работает с абстрактной геометрией `SweptCircle`, а не с `SpaceShip` напрямую – благодаря этому на Шаге 10 метеоритный кластер (`SpaceBattle.Rules`) переиспользует `ICollisionDetector` без наследования `Meteorite` от `SpaceShip`.
- **Закрытые инварианты / риски:**
  - **Hot Spot `HS-7` (туннелирование скоростных ракет):** `ContinuousCollisionDetector` аналитически решает квадратное уравнение сближения двух окружностей в относительной системе координат `|p0 + v*t|^2 <= (R1 + R2)^2` на `t ∈ [0, 1]`. Проверено тестом с `V = 1000 >> 2R = 5`: попадание фиксируется на точном `t ≈ 0.4975` без суб-шагов и без накопления погрешности.
  - **Поток `3.11` (Ничья при взаимном уничтожении):** `StandardVictoryConditionsPolicy` при `aliveFleetCount == 0` всегда возвращает `Draw(MutualDestruction)`, а при достижении `currentTick >= maxTicks` – `Draw(TickLimitReached)`.
  - **Поток `3.12` (Детерминированный периодический обзор):** `PeriodicSensorPolicy` проверяет интервал `tickNumber % RefreshIntervalTicks == 0`, фильтрует уничтоженные корабли и неактивные ракеты по квадрату дистанции (без лишних `Sqrt`) и канонически сортирует проекции по `ShipId` / `MissileId`.
  - **100% Line (`2121/2121`), Branch (`484/484`) & Method (`423/423`) Coverage** по `SpaceBattle.BattleCore` (73 теста), 0 предупреждений в `Release`, все 11 архитектурных фитнес-тестов зелёные.
- **Тезисы для защиты:**
  - *Как закрыт риск туннелирования скоростных ракет (`HS-7`)?* Аналитическим CCD (`ContinuousCollisionDetector`) в относительном пространстве скоростей на отрезке такта `[0, 1]`, а не дискретной проверкой конечных точек и не дроблением тика на суб-шаги (которые копят ошибку округления).
  - *Почему `ICollisionDetector` принимает `SweptCircle`, а не `(MissileEntity, SpaceShip)`?* Чтобы сохранить **SRP**, **ISP** и **LSP**: физика коллизий не зависит от доменных сущностей и без изменений переиспользуется в Контексте 4 для столкновений метеоритов с кораблями и ракетами.
  - *Как у вас предотвращается преимущество первого при одновременной гибели флотилий?* На уровне политики `StandardVictoryConditionsPolicy` (Поток `3.11`) при 0 живых флотилий возвращается `Draw(MutualDestruction)`, а на Шаге 6 `BattleSession` будет применять урон всех попаданий такта единым пакетом (`HS-6`).

</details>

---

#### Шаг 6. Точки расширения ядра и детерминированный цикл `BattleSession` (`SpaceBattle.BattleCore`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `3.1` (Инициализация сессии и боевые такты), `3.6` (Статус флотилий и завершение сессии); **Hot Spot `HS-6`** (Tick Phase Race – недетерминированный порядок урона).
- **Проекты:** `SpaceBattle.BattleCore`, `tests/SpaceBattle.BattleCore.Tests`.
- **Что реализуется:**
  - Порты расширения ядра для Контекста 4 (инверсия зависимостей – **DIP**):
    - `IBattleActionInterceptor` (проверка и перехват команд *до* изменения координат корабля: `Allow` / `Block(reason)` + хук фиксации расхода после подтверждения).
    - `ITickPhaseHook` (синхронные точки подключения модулей среды на фазах такта: начало такта, перемещение среды, дополнительные коллизии, завершение такта).
    - `IRuleExecutionPipeline` (+ `NoOpRuleExecutionPipeline` по умолчанию, чтобы ядро работало автономно без Контекста 4).
  - Агрегат `BattleSession` + `BattleSessionConfig` (с валидацией расстановки; отмена сессии при нарушении инварианта готовности).
  - **Детерминированный конвейер фаз одного такта** (закрывает `HS-6`):
    1. Инкремент номера такта (`TickIncremented`) и пересчёт сенсоров по интервалу.
    2. Запрос команд у ботов в фиксированном каноническом порядке (`FleetId`, `ShipId`).
    3. Выполнение команд кораблей через `IRuleExecutionPipeline` (блокировка по ресурсам *до* сдвига координат).
    4. Движение активных ракет и фаза перемещения объектов среды (`ITickPhaseHook`).
    5. Единая фаза CCD-коллизий с **накоплением всех попаданий такта** и **одновременным применением урона** (исключает преимущество порядка обхода списка кораблей – решение `HS-6`).
    6. Определение статуса флотилий и `IVictoryConditionsPolicy`; при завершении – смена состояния сессии и генерация `BattleSessionCompletedEvent`.
  - Read Models ядра: `SectorRadarSnapshot`, `FleetTelemetrySnapshot` (неизменяемые проекции кадра для наблюдателей).
- **Принципы и паттерны:** **Template Method / Deterministic Tick Pipeline**, **Interceptor**, **Null Object** (`NoOpRuleExecutionPipeline`), **Domain Events**, **DIP**, **OCP**.
- **Критерий приёмки:** `BattleSession` полностью автономен (работает без `SpaceBattle.Rules`), генерирует `BattleSessionCompletedEvent` и гарантирует симметричность взаимного урона на одном такте.
- **Рекомендуемый коммит:** `feat(core): implement BattleSession deterministic tick pipeline and interceptor ports`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 6</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.BattleCore/Extensions/`: `ActionInterceptionDecision.cs`, `BattleActionContext.cs`, `IBattleActionInterceptor.cs`, `TickPhase.cs`, `ShipTickTrajectory.cs`, `MissileTickTrajectory.cs`, `ITickPhaseContext.cs`, `ITickPhaseHook.cs`, `IRuleExecutionPipeline.cs`, `NoOpRuleExecutionPipeline.cs`.
  - `src/SpaceBattle.BattleCore/Session/`: `BattleSessionStatus.cs`, `BattleSessionConfig.cs`, `BattleFleetParticipant.cs`, `BattleSessionPolicies.cs`, `BattleSessionEvents.cs` (`BattleSessionInitializedEvent`, `BattleSessionCancelledEvent`, `BattleTickIncrementedEvent`, `BattleCommandBlockedEvent`, `BattleCommandRejectedEvent`, `BattleSessionFinishedEvent`), `FleetTelemetrySnapshot.cs`, `SectorRadarSnapshot.cs`, `TickExecutionReport.cs`, `BattleSession.cs`.
  - `tests/SpaceBattle.BattleCore.Tests/`: `ExtensionPortsTests.cs`, `BattleSessionTests.cs`.
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл шагов 1–5 не редактировался – вся функциональность добавлена строго новыми файлами.
- **Применённые паттерны и принципы SOLID:**
  - **Deterministic Tick Pipeline / Template Method (`BattleSession.StepTick`):** жёстко фиксирует 6 последовательных фаз такта: `1)` инкремент тика, `TickStart` и периодическое обновление сенсоров; `2)` сбор команд всех ботов в каноническом порядке `FleetId ASC` до любых мутаций; `3)` полиморфное исполнение команд в каноническом порядке `ShipId ASC` через `IBattleCommand.Execute` без `switch`-лесенок по типам; `4)` движение активных ракет и хук `EnvironmentMovement`; `5)` единая фаза CCD-коллизий + хук `CollisionResolution` + пакетное одновременное применение урона; `6)` оценка статуса флотилий, `IVictoryConditionsPolicy`, генерация `BattleSessionCompletedEvent` и хук `TickEnd`.
  - **Two-Phase Interceptor (`IBattleActionInterceptor`):** разделяет проверку `BeforeAction` (read-only до мутации состояния корабля) и фиксацию расхода `AfterActionCommitted` (строго после подтверждения всеми интерцепторами и ядром). Исключает утечку ресурсов и побочные эффекты при блокировке команды любым правилом или при отказе ядра (выход за границы сектора, перезарядка оружия).
  - **Null Object (`NoOpRuleExecutionPipeline`) + DIP/ISP (`IRuleExecutionPipeline : IBattleActionInterceptor, ITickPhaseHook`):** `BattleSession` полностью автономен без Контекста 4 и не использует GoF Singleton; будущие ресурсные плагины реализуют только `IBattleActionInterceptor`, средовые плагины (метеориты, заправщик) – только `ITickPhaseHook`, а `RuleBus` объединит их через `IRuleExecutionPipeline`.
  - **Controlled Extension Context (`ITickPhaseContext`):** даёт внешним плагинам (Контекст 4) безопасный доступ к `SweptCircle`-траекториям кораблей/ракет (`ShipTickTrajectory`, `MissileTickTrajectory`), `ICollisionDetector`, `IRandomSource`, `QueueShipDamage` (в тот же пакет одновременного урона, что и ракеты!) и `DeactivateMissile` строго в фазе `CollisionResolution` без утечки внутренних мутабельных коллекций агрегата.
  - **CQRS Read Models (`SectorRadarSnapshot`, `FleetTelemetrySnapshot`, `TickExecutionReport`):** неизменяемые кадры состояния арены для наблюдателей (граница Контекста 6 и будущей 2D-консоли).
- **Закрытые инварианты / риски:**
  - **Hot Spot `HS-6` (Tick Phase Race):** флотилии канонически упорядочиваются по `FleetId` при инициализации (независимо от порядка регистрации), боты опрашиваются до мутаций фазы 3, а все попадания такта (как от ракет, так и от будущих метеоритов) накапливаются в `pendingDamageByShip` и применяются единым пакетом в фазе 5 – взаимное уничтожение на одном такте гарантированно даёт `Draw (MutualDestruction)`.
  - **Усиление защиты `HS-7` на границе сектора:** ракеты проверяются на CCD-столкновения *до* деактивации по `OutOfBounds`, поэтому скоростная ракета (`V = 500`), пролетающая сквозь врага и вылетающая за стену за один такт, корректно регистрирует `HitTarget`.
  - **Поток `3.10` (отмена сессии):** нарушение инвариантов готовности арены или несовпадение `SectorBounds` переводит сессию в статус `Cancelled` с записью `BattleSessionCancelledEvent` и запретом дальнейшего запуска тиков.
  - **Детерминированные `MissileId`:** генерируются из `(Seed, CurrentTick, _missileSequence)` через `BinaryPrimitives` без `Guid.NewGuid()` и без смещения потока `IRandomSource`, обеспечивая идентичные ID и порядок ракет при воспроизведении боя.
  - **100% Line (`3174/3174`), Branch (`676/676`) & Method (`603/603`) Coverage** по `SpaceBattle.BattleCore` (88 тестов), **100%** по `SpaceBattle.Contracts` (24 теста), 0 предупреждений в `Release`, все 11 архитектурных фитнес-тестов зелёные.
- **Тезисы для защиты:**
  - *Как в `BattleSession` решена проблема преимущества первого игрока (`HS-6`)?* Тремя инвариантами: канонической сортировкой флотилий и кораблей по ID, полным разделением фазы опроса ботов (фаза 2) и фазы мутаций (фаза 3), а также накоплением всех попаданий такта с единым пакетным применением урона в фазе 5 (поэтому одновременная гибель всегда даёт `Draw`).
  - *Почему у `IBattleActionInterceptor` два метода (`BeforeAction` и `AfterActionCommitted`), а не один?* Чтобы гарантировать атомарность в цепочке плагинов: если первый интерцептор разрешил манёвр, а второй заблокировал (или ядро отклонило манёвр из-за границы сектора), списание топлива/БК в первом интерцепторе не произойдёт.
  - *Почему `BattleSession` хранит `IIntegrationEventPublisher` не как поле, а принимает в `PublishCompletionAsync`?* Чтобы доменный агрегат оставался однопоточным и свободным от несериализуемых инфраструктурных ссылок (требование JSON-сериализуемости и миграции потоков на Шаге 14).

</details>

---

#### Шаг 7. Комплексное тестирование Контекста 3 и проверка детерминизма (`SpaceBattle.BattleCore.Tests`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** регрессионная верификация всех потоков `3.1`–`3.12`, `HS-6`, `HS-7`.
- **Проекты:** `tests/SpaceBattle.BattleCore.Tests`.
- **Что реализуется:**
  - Вспомогательные `TestDataBuilder`-ы и скриптовые тестовые боты (`ScriptedBotCommandSource`).
  - Сквозные сценарные тесты Контекста 3:
    - Полный бой до уничтожения флотилии и публикация `BattleSessionCompletedEvent`.
    - Симметричная дуэль (одновременные фатальные ракеты в одном такте) → `Draw`, независимо от порядка регистрации флотилий (`HS-6`).
    - Воспроизводимость (Determinism Test): два независимых запуска с одинаковым `seed` и командами дают идентичные координаты и события на каждом такте.
    - Проверка отмены сессии при нарушении инварианта расстановки (`3.10`).
  - Удаление шаблонного `UnitTest1.cs` (если остался).
- **Принципы и паттерны:** **Test Data Builder**, **Stub / Fake**, **Deterministic Replay Testing**.
- **Критерий приёмки:** 100% потоков Контекста 3 покрыты тестами; сборка и прогон `dotnet test` зелёные.
- **Рекомендуемый коммит:** `test(core): add end-to-end simulation, determinism and HS-6/HS-7 tests`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 7</strong></summary>

- **Созданные/изменённые файлы:**
  - `tests/SpaceBattle.BattleCore.Tests/EndToEnd/`: `BattleScenarioBuilder.cs`, `ScriptedBotCommandSource.cs`, `RecordingIntegrationEventPublisher.cs`, `BattleCoreEndToEndTests.cs`.
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл в `src/` не изменялся – вся регрессионная обвязка добавлена строго новыми файлами в тестовом проекте.
- **Применённые паттерны и принципы SOLID:**
  - **Test Data Builder (`BattleScenarioBuilder`):** декларативная сборка полных сценариев боя поверх каталогов `ShipClassCatalog` (`3.7`), `WeaponCatalog` (`3.8`), `FleetCompositionBuilder` (`3.10`) и `BattleSession` (`3.1`) без дублирования boilerplate-кода.
  - **Proxy-агент и Stub/Fake (`ScriptedBotCommandSource`, `RecordingIntegrationEventPublisher`):** сквозное интеграционное тестирование всей механики боя через детерминированных Proxy-агентов (паттерн с `PRAC06`: молчащий агент-мишень против скриптового атакующего) и проверка публикации `BattleSessionCompletedEvent` через порт `IIntegrationEventPublisher` (граница `3 → 5`).
  - **Deterministic Replay Testing:** потиковое сравнение двух полностью независимых прогонов сложного боя с одинаковым `seed` (включая периодические сенсоры, пробитие щитов и выборку `IRandomSource` в фазе коллизий) подтверждает 100% совпадение координат, курсов, щитов/корпусов, детерминированных `MissileId`, снимков радара и последовательности доменных событий.
- **Закрытые инварианты / риски:**
  - Сквозная регрессия всех потоков Event Storming `3.1`–`3.12` (каталоги → расстановка → такты → движение/поворот/пуск/макрокоманда → CCD → модель урона → сенсоры по расписанию → статус флотилий → победа/ничья → `BattleSessionCompletedEvent`).
  - **Hot Spot `HS-6`:** симметричная многокорабельная дуэль при прямом и обратном порядке регистрации участников даёт идентичную ничью `Draw (MutualDestruction)` и потиково совпадающие `SectorRadarSnapshot`.
  - **Hot Spot `HS-7`:** гиперзвуковая ракета (`V = 250 >> 2R = 10`) перехватывает движущийся поперёк корабль в точке расчётного столкновения ($t = 0.4$) до деактивации за границей арены (`OutOfBounds`).
  - **Поток `3.10`:** наложение хитбоксов между флотилиями и несовпадение `SectorBounds` гарантированно переводят сессию в `Cancelled` с блокировкой тиков и публикации.
  - **95/95 тестов `SpaceBattle.BattleCore.Tests`** и **11/11 `SpaceBattle.Architecture.Tests`** зелёные; сохранено **100% Line, Branch & Method Coverage** по `SpaceBattle.BattleCore` и 0 предупреждений в `Release`.
- **Тезисы для защиты:**
  - *Как вы доказываете, что система работает не только по частям, но и целиком?* По паттерну интеграционного тестирования через Proxy-агентов (`PRAC06`): подменяем клиентов на детерминированных `ScriptedBotCommandSource` и прогоняем полный бой от каталогов до публикации `BattleSessionCompletedEvent`.
  - *Как доказана воспроизводимость симуляции?* Два независимых запуска с одинаковым `seed` сверяют каждый такт: координаты, курсы, HP, `MissileId`, `SectorRadarSnapshot`, поток доменных событий и итоговый `BattleSessionCompletedEvent` полностью совпадают.

</details>

---

### Фаза 2. Контекст 4 – Модуль правил, ресурсов и среды (`SpaceBattle.Rules`)

#### Шаг 8. Шина динамических правил `RuleBus` и детерминированный пайплайн (`SpaceBattle.Rules`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Поток `4.7` (Подключение модификаторов правил и исполнение цепочки); **Hot Spot `HS-9`** (нарушение детерминизма параллельными плагинами).
- **Проекты:** `SpaceBattle.Rules`, `tests/SpaceBattle.Rules.Tests`.
- **Что реализуется:**
  - Агрегат `RuleBus` (реализует `IRuleExecutionPipeline` из `BattleCore`), `IRulePlugin` (объединяет метаданные `RuleId`, `Priority`, опциональные `IBattleActionInterceptor` и `ITickPhaseHook`).
  - `RuleBusBuilder`: декларативная сборка набора правил для конкретной сессии боя (поддержка произвольных комбинаций правил без изменения ядра).
  - **Решение `HS-9`:** строго синхронное последовательное исполнение плагинов в детерминированном порядке `(Priority ASC, RuleId ASC)` без несинхронизированного параллелизма и с короткозамкнутой остановкой при блокировке команды (`short-circuit`).
  - **Расширения по курсу ООАиП (задел под защиту):** поддержка транзакционности макрокоманд через локальный журнал транзакций (2PC in-memory, `PRAC04`), остановка длительной команды за `O(1)` через `BridgeCommand` + `NullBattleCommand` (`PRAC03`, `PRAC06`), а также иерархические скоупы IoC (`ThreadLocal` + обёртка смены скоупа + Copy-on-Write скоуп-посредник для горячего обновления, `PRAC04`).
  - Read Model: `RuleBusExecutionLog` (журнал подключённых модификаторов и срабатываний интерцепторов на тактах).
  - Удаление шаблонного `src/SpaceBattle.Rules/Class1.cs` и unit-тесты порядка исполнения и короткого замыкания.
- **Принципы и паттерны:** **Chain of Responsibility**, **Composite**, **Builder**, **Registry**, **OCP**, **DIP**.
- **Критерий приёмки:** порядок регистрации плагинов в `RuleBus` не меняет порядок их исполнения при заданных приоритетах; блокировка первым интерцептором предотвращает побочные эффекты последующих.
- **Рекомендуемый коммит:** `feat(rules): implement deterministic RuleBus pipeline and execution log`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 8</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Rules/Bus/`: `IRulePlugin.cs`, `RulePlugin.cs`, `RulePluginDescriptor.cs`, `RuleExecutionStage.cs`, `RuleExecutionOutcome.cs`, `RuleExecutionLogEntry.cs`, `RuleBusExecutionLog.cs`, `RuleBusEvents.cs` (`RulePluginAttachedEvent`, `RuleInterceptorsAppliedEvent`), `IRuleBusBuilder.cs`, `RuleBusBuilder.cs`, `RuleBus.cs` (удалён шаблонный `Class1.cs`).
  - `src/SpaceBattle.Rules/Commands/`: `BridgeBattleCommand.cs` (`Bridge` + `O(1)` остановка через `NullBattleCommand`).
  - `src/SpaceBattle.Rules/Transactions/`: `TransactionStatus.cs`, `RuleStateKey.cs`, `TransactionalStateStore.cs` (локальный 2PC-журнал транзакций в памяти).
  - `src/SpaceBattle.Rules/Scoping/`: `IRuleScope.cs`, `DictionaryRuleScope.cs`, `ConcurrentRuleScope.cs`, `HotSwapProxyRuleScope.cs`, `ScopedRuleContainer.cs`, `ScopedBattleCommand.cs`.
  - `tests/SpaceBattle.Rules.Tests/`: `FixedTimeProvider.cs`, `RuleBusTests.cs`, `BridgeAndTransactionsTests.cs`, `ScopedRuleContainerTests.cs` (удалён шаблонный `UnitTest1.cs`).
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл в `SpaceBattle.Contracts` и `SpaceBattle.BattleCore` не изменялся; в `SpaceBattle.Rules` 0 `switch`-выражений.
- **Применённые паттерны и принципы SOLID:**
  - **Chain of Responsibility / Composite (`RuleBus : IRuleExecutionPipeline`):** объединяет произвольный набор `IRulePlugin` в единый синхронный конвейер для `BattleSession` (DIP/OCP) с короткозамкнутой остановкой (`short-circuit`) в `BeforeAction` и гарантией заполнения `BlockedByRuleId`.
  - **Builder без `Build()` в интерфейсе (`IRuleBusBuilder` + `RuleBusBuilder`):** соблюдает правило LSP из `PRAC05`/`LEC07`, валидирует уникальность `RuleId` и непустое поведение плагинов и канонически сортирует их по `(Priority ASC, RuleId ASC)`.
  - **ISP (`IRulePlugin`):** разделяет опциональные `IBattleActionInterceptor` (ресурсные правила шага 9) и `ITickPhaseHook` (среда шагов 10–11), позволяя плагинам реализовывать только нужную роль.
  - **Bridge + Null Object (`BridgeBattleCommand`):** прозрачно подменяет внутреннюю `IBattleCommand` или мгновенно останавливает её за `O(1)` через `NullBattleCommand` без линейного поиска по очередям (`PRAC03`, `PRAC06`).
  - **In-Memory 2PC Transaction Journal (`TransactionalStateStore<TValue>`):** скрывает двухфазный журнал транзакций за `TryGetValue`/`SetValue` (`PRAC04`): при отказе или исключении в `ExecuteAtomic` изменения отбрасываются без компенсирующих действий, при перезаписи закоммиченного ключа выполняется перенос в основную таблицу, а метод `Compact()` («вакуум» журнала) переносит все подтверждённые записи в `_mainTable` и очищает историю завершённых транзакций (защита от утечек памяти на длинных сессиях; аналогично в `RuleBus` добавлен `ClearExecutionLog()`).
  - **Hierarchical IoC Scopes + Proxy + Decorator (`ScopedRuleContainer`, `ConcurrentRuleScope`, `DictionaryRuleScope`, `HotSwapProxyRuleScope`, `ScopedBattleCommand`):** реализует 4-уровневую иерархию `GameScope → HotSwapProxyRuleScope → SharedGameRulesScope → ConcurrentRootScope` с экземплярным `ThreadLocal<IRuleScope?>` (без статического состояния и без GoF Singleton!), атомарным Copy-on-Write горячим обновлением через `Volatile.Write` и прозрачной сменой/восстановлением скоупа в `finally` (`PRAC04`).
- **Закрытые инварианты / риски:**
  - **Hot Spot `HS-9`:** строго последовательное синхронное исполнение плагинов в каноническом порядке `(Priority ASC, RuleId ASC)` независимо от порядка их добавления в `RuleBusBuilder`; проверено тестом и живой интеграцией в `BattleSession` (блокировка на 2-м тике оставляет корабль на месте и не вызывает `AfterActionCommitted`).
  - **Поток `4.7`:** фиксируются события `RulePluginAttachedEvent`, `RuleInterceptorsAppliedEvent` и Read Model `RuleBusExecutionLog` с полной хронологией вызовов.
  - **100% Line (`575/575`), Branch (`114/114`) & Method (`108/108`) Coverage** по `SpaceBattle.Rules` (12 тестов), сохранено 100% по `BattleCore` (`3174/3174`, 95 тестов) и `Contracts` (`438/438`, 24 теста), 0 предупреждений в `Release`, все 11 архитектурных тестов зелёные.
- **Тезисы для защиты:**
  - *Как в `RuleBus` закрыт `HS-9`?* Плагины сортируются канонически по `(Priority ASC, RuleId ASC)` и выполняются строго синхронно без параллельной мутации состояния; первая же блокировка в `BeforeAction` прерывает цепочку (`short-circuit`), не допуская побочных эффектов в последующих интерцепторах и в `BattleSession`.
  - *Зачем нужен `HotSwapProxyRuleScope` между скоупами игр и общим игровым скоупом (`PRAC04`)?* Чтобы без остановки игр и без блокировок переключить сразу все игровые скоупы на новую Copy-on-Write копию общих правил одной атомарной подменой ссылки `Volatile.Write`.
  - *Почему `ScopedRuleContainer` не нарушает запрет на GoF Singleton и статические поля?* `ThreadLocal<IRuleScope?>` является экземплярным полем `ScopedRuleContainer : IDisposable`, передаваемого через DI/конструкторы (`ScopedBattleCommand`), поэтому в сборке нет ни одного статического мутабельного поля (подтверждено `DomainConventionsTests`).

</details>

---

#### Шаг 9. Интерцепторы ресурсов: Топливный бак и Боекомплект (`SpaceBattle.Rules`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `4.1` (Топливо за перемещение), `4.2` (Топливо за поворот), `4.3` (Боекомплект ракет); инварианты `F >= 0`, блокировка маневра *до* изменения координат.
- **Проекты:** `SpaceBattle.Rules`, `tests/SpaceBattle.Rules.Tests`.
- **Что реализуется:**
  - Агрегат `ShipFuelTank` (баланс `Fuel >= 0`, `Capacity`, методы `CanConsume`, `Consume`, `Refill`; запрет отрицательного расхода и переполнения выше `Capacity`).
  - Агрегат `ShipAmmoBay` (остаток ракет `Count >= 0`, методы `HasAmmo`, `ConsumeMissile`).
  - Плагины-интерцепторы:
    - `FuelRulePlugin` (`FuelConsumptionInterceptor`): проверяет баланс *до* сдвига/поворота корабля; при `Balance < Cost` блокирует маневр (координаты и курс корабля не меняются!) и фиксирует событие `MoveBlockedByFuel` / `RotateBlockedByFuel`; при успехе списывает топливо.
    - `AmmoRulePlugin` (`AmmoConsumptionInterceptor`): при `Ammo == 0` блокирует пуск (`MissileLaunchBlockedByEmptyAmmo`); при успехе списывает 1 ракету.
  - Read Model: `ShipResourcesSummary` (сводка топлива и БК по кораблям).
  - Интеграционные unit-тесты с `BattleSession`: корабль с 0 топлива остаётся в исходной точке; при отключённом `FuelRulePlugin` (чистый `BattleCore`) корабль движется без ограничений (демонстрация OCP!).
- **Принципы и паттерны:** **Interceptor**, **Guard / Pre-condition**, **Aggregate Root**, **OCP**, **SRP**.
- **Критерий приёмки:** инварианты `F >= 0` и «координаты не меняются при блокировке» доказаны тестами; подключение/отключение правил не требует правок в `BattleCore`.
- **Рекомендуемый коммит:** `feat(rules): add fuel tank and ammo bay resource interceptors`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 9</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Rules/Resources/`: `ResourceEvents.cs` (`FuelConsumedEvent`, `FuelRefilledEvent`, `MoveBlockedByFuelEvent`, `RotateBlockedByFuelEvent`, `AmmoConsumedEvent`, `MissileLaunchBlockedByEmptyAmmoEvent`), `ShipFuelTank.cs`, `ShipAmmoBay.cs`, `IShipFuelRegistry.cs`, `ShipFuelRegistry.cs`, `IShipAmmoRegistry.cs`, `ShipAmmoRegistry.cs`, `FuelConsumptionConfig.cs`, `FuelActionCostPolicies.cs` (`IFuelActionCostPolicy`, `MoveFuelActionPolicy`, `RotateFuelActionPolicy`), `FuelConsumptionInterceptor.cs`, `FuelRulePlugin.cs`, `AmmoConsumptionInterceptor.cs`, `AmmoRulePlugin.cs`, `ShipResourceEntry.cs`, `ShipResourcesSummary.cs`.
  - `tests/SpaceBattle.Rules.Tests/`: `ResourceInterceptorsTests.cs`.
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл в `SpaceBattle.Contracts`, `SpaceBattle.BattleCore` и модулях шага 8 (`SpaceBattle.Rules/Bus`, `Commands`, `Scoping`, `Transactions`) не редактировался – вся логика ресурсов добавлена строго новыми файлами; в коде `0` `switch`-выражений по типам команд.
- **Применённые паттерны и принципы SOLID:**
  - **Aggregate Root + Result Pattern (`ShipFuelTank`, `ShipAmmoBay`):** инкапсулируют строгие ресурсные инварианты `0 <= Balance <= Capacity` и `0 <= Count <= Capacity`; все бизнес-отказы (`FuelTank.NegativeConsumption`, `FuelTank.InsufficientFuel`, `FuelTank.CapacityExceeded`, `AmmoBay.Empty`) возвращаются через `DomainResult`, а не через исключения.
  - **Two-Phase Interceptor & Guard (`FuelConsumptionInterceptor`, `AmmoConsumptionInterceptor`):** фаза `BeforeAction` проверяет наличие ресурса *до* изменения координат/курса корабля или создания ракеты и при нехватке блокирует действие без побочных эффектов; фаза `AfterActionCommitted` списывает топливо/ракету строго после подтверждения ядром (если `BattleSession` отклоняет ход, например из-за выхода за `SectorBounds` или перезарядки, ресурсы не теряются).
  - **Strategy / Polymorphic Dispatch (`IFuelActionCostPolicy` + `MoveFuelActionPolicy` / `RotateFuelActionPolicy`):** вместо `switch`/`if`-лесенки по типам действий `FuelConsumptionInterceptor` диспетчеризует расчёт стоимости и создание доменного события через словарь `Dictionary<string, IFuelActionCostPolicy>`, позволяя добавлять новые топливоёмкие команды без правки интерцептора (**OCP**).
  - **ISP & Registry (`FuelRulePlugin`, `AmmoRulePlugin`, `IShipFuelRegistry`, `IShipAmmoRegistry`):** плагины реализуют `IRulePlugin` только с `ActionInterceptor` (`TickPhaseHook == null`), а выделение `IShipFuelRegistry` заранее готовит чистую точку координации (Mediator) для автопилота корабля-заправщика на Шаге 11 без связи с `FuelRulePlugin`.
  - **CQRS Read Model (`ShipResourcesSummary`, `ShipResourceEntry`):** неизменяемая канонически отсортированная по `ShipId` сводка топлива и боекомплекта по кораблям (поддерживает режимы только топливо, только БК и объединённый снимок).
- **Закрытые инварианты / риски:**
  - **Потоки `4.1`–`4.3`:** при `Balance < Cost` (`MoveBlockedByFuelEvent` / `RotateBlockedByFuelEvent`) и при `Ammo == 0` (`MissileLaunchBlockedByEmptyAmmoEvent`) координаты, курс и список активных ракет не изменяются, а остатки гарантированно не уходят ниже `0` и не переполняют `Capacity` при дозаправке (`Refill`).
  - **Доказанный OCP в сквозном тесте с `BattleSession`:** одна и та же сессия с одинаковыми ботами и расстановкой при подключённых `FuelRulePlugin` и `AmmoRulePlugin` останавливает корабль после исчерпания бака/БК, а без плагинов (`NoOpRuleExecutionPipeline`) выполняет все манёвры и пуски без ограничений – при `0` правок в `SpaceBattle.BattleCore`.
  - **100% Line (`1219/1219`), Branch (`244/244`) & Method (`248/248`) Coverage** по `SpaceBattle.Rules` (19 тестов), сохранено 100% по `BattleCore` (`3174/3174`, 95 тестов) и `Contracts` (`438/438`, 24 теста), `0` предупреждений в `Release`, все `11` архитектурных фитнес-тестов зелёные.
- **Тезисы для защиты:**
  - *Как гарантируется, что корабль с нулевым топливом не сдвинется с места и не потеряет топливо при ошибке ядра?* За счёт двухфазного контракта `IBattleActionInterceptor`: `BeforeAction` срабатывает в `BattleSession` *до* `SpaceShip.MoveStraight()`/`Rotate()` и блокирует ход без мутаций, а списание выполняется в `AfterActionCommitted` только после успешного выполнения команды в ядре (проверено тестом на отказ по `BattleSession.ShipOutOfBounds`).
  - *Почему в `FuelConsumptionInterceptor` нет `switch` между перемещением и поворотом?* Для соблюдения OCP и требований курса по отказу от ручного `switch` по типам: каждое ресурсоёмкое действие описывается стратегией `IFuelActionCostPolicy` (`MoveFuelActionPolicy`, `RotateFuelActionPolicy`), зарегистрированной по каноническому `ActionType`.
  - *Зачем введены `IShipFuelRegistry` и `IShipAmmoRegistry`, а не словари прямо внутри `FuelRulePlugin`?* Чтобы соблюсти SRP и подготовить Шаг 11 (`RefuelerRulePlugin`): заправщик сможет читать баланс баков и вызывать `ShipFuelTank.Refill(...)` через `IShipFuelRegistry` без правки `FuelRulePlugin` и без жёсткой связности между плагинами.

</details>

---

#### Шаг 10. Среда боя: Метеоритный кластер (`SpaceBattle.Rules`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `4.4` (Периодический спавн и движение метеоритов), `4.5` (Столкновение корабля и ракеты с метеоритом); инвариант `V = const`.
- **Проекты:** `SpaceBattle.Rules`, `tests/SpaceBattle.Rules.Tests`.
- **Что реализуется:**
  - Агрегат `MeteoriteCluster` и сущность `MeteoriteEntity` (позиция, постоянный вектор скорости `V = const`, радиус, сила удара/масса).
  - Политика спавна на границе сектора `IMeteoriteSpawner` (детерминированная генерация через `IRandomSource` по заданному интервалу тактов).
  - Политика оценки удара `IMeteoriteImpactPolicy` (при фатальной силе удара – немедленный вывод корабля из строя, иначе – урон; ракета при столкновении с метеоритом уничтожается).
  - Плагин `MeteoriteRulePlugin` (`ITickPhaseHook`): спавн, движение на такте, переиспользование `ICollisionDetector` (CCD) из `BattleCore` для столкновений с кораблями и ракетами.
  - Read Model: `CosmicHazardsRadar`.
  - Unit-тесты: постоянство скорости `V = const`, детерминизм спавна, уничтожение корабля при фатальном ударе, перехват ракеты метеоритом.
- **Принципы и паттерны:** **Plugin / Hook**, **Factory**, **Strategy** (`IMeteoriteImpactPolicy`), **Reuse via Composition (CCD)**.
- **Критерий приёмки:** метеориты полностью работают как внешний плагин в `RuleBus` и не требуют изменений в `BattleCore`.
- **Рекомендуемый коммит:** `feat(rules): add meteorite cluster environment plugin and collisions`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 10</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Rules/Meteorites/`: `MeteoriteId.cs`, `MeteoriteJsonConverters.cs` (`MeteoriteIdJsonConverter`, `MeteoriteSpawnConfigJsonConverter`, `CosmicHazardsRadarJsonConverter`), `MeteoriteDeactivationReason.cs`, `MeteoriteEvents.cs` (`MeteoriteSpawnedEvent`, `MeteoriteMovedEvent`, `MeteoriteDeactivatedEvent`, `MeteoriteShipCollisionEvent`, `MeteoriteMissileCollisionEvent` с полной валидацией инвариантов и нормализацией UTC), `MeteoriteTelemetry.cs`, `MeteoriteTickTrajectory.cs`, `MeteoriteEntity.cs`, `MeteoriteSpawnConfig.cs`, `IMeteoriteSpawner.cs`, `BoundaryMeteoriteSpawner.cs`, `MeteoriteImpactOutcomes.cs`, `IMeteoriteImpactPolicy.cs`, `ThresholdMeteoriteImpactPolicy.cs`, `CosmicHazardsRadar.cs`, `MeteoriteCluster.cs`, `MeteoriteTickPhaseHook.cs`, `MeteoriteRulePlugin.cs`.
  - `tests/SpaceBattle.Rules.Tests/`: `MeteoriteClusterTests.cs` (`10` тестовых наборов: модульные, JSON round-trip, хронология `TimeOfImpact`, защита от переполнения + сквозные интеграционные сценарии с `BattleSession` и `RuleBus`).
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл в `SpaceBattle.Contracts`, `SpaceBattle.BattleCore` и ранее завершённых модулях `SpaceBattle.Rules` (`Bus`, `Commands`, `Scoping`, `Transactions`, `Resources`) не редактировался; в исполняемом коде `0` `switch`-выражений.
- **Применённые паттерны и принципы SOLID:**
  - **Strict LSP & ISP (`MeteoriteEntity : IMovable`, `MeteoriteRulePlugin : IRulePlugin`):** метеорит реализует только `IMovable` (без `IRotatable`), а свойство `Velocity` доступно только для чтения (`get;`), закрепляя инвариант `V = const` на уровне системы типов; `MeteoriteRulePlugin` реализует только `ITickPhaseHook` (`ActionInterceptor == null`, приоритет по умолчанию `30`, `rules.meteorites`).
  - **Plugin / Hook + Table-Driven Dispatch (`MeteoriteTickPhaseHook`):** вместо `switch (context.Phase)` используется словарь обработчиков фаз (`TickStart` → спавн, `EnvironmentMovement` → движение и сбор `SweptCircle`-траекторий, `CollisionResolution` → CCD-коллизии и очистка вылетевших за границы); фаза `TickEnd` игнорируется без побочных эффектов.
  - **Factory + Strategy (`IMeteoriteSpawner`, `BoundaryMeteoriteSpawner`, `MeteoriteSpawnConfig`):** детерминированный спавн на одной из 4 границ `SectorBounds` через таблицу `BoundaryEdge[]` (без `switch` и с гарантированно направленным внутрь сектора вектором скорости) и `IRandomSource` из `ITickPhaseContext`.
  - **Strategy (`IMeteoriteImpactPolicy`, `ThresholdMeteoriteImpactPolicy`):** разделяет фатальные (`ImpactForce >= FatalImpactForceThreshold` → постановка в очередь летального урона `Shield + Hull`) и нефатальные столкновения с кораблями, а также управляет разрушением метеорита при ударе о корабль или перехвате ракеты.
  - **Reuse via Composition (CCD & `HS-6`/`HS-7`):** `MeteoriteTickPhaseHook` напрямую переиспользует `context.CollisionDetector` (`ContinuousCollisionDetector`) поверх `SweptCircle` из `BattleCore`, отправляет урон кораблям через `context.QueueShipDamage(...)` в единый одновременный пакет урона такта (`HS-6`), уничтожает перехваченные ракеты через `context.DeactivateMissile(...)` и удаляет вылетевшие за границы метеориты строго *после* `CollisionResolution` (`HS-7`).
  - **CQRS Read Model & JSON Round-Trip (`CosmicHazardsRadar`, `MeteoriteTelemetry`, `MeteoriteSpawnConfig`, `MeteoriteJsonConverters`):** неизменяемый канонически отсортированный по `MeteoriteId` снимок активных космических угроз на такте с защитными read-only обёртками (`Array.AsReadOnly`) и полной JSON-сериализуемостью всех value objects, телеметрии, событий и Read Model (включая `MeteoriteId` как ключ словаря и `JsonIgnoreCondition.WhenWritingDefault`).
- **Закрытые инварианты / риски:**
  - **Поток `4.4` (`V = const` и детерминизм):** постоянство вектора скорости и побитовая воспроизводимость спавна, траекторий, `MeteoriteId` и снимков `CosmicHazardsRadar` при одинаковом `seed` доказаны сквозным тестом с двумя независимыми `BattleSession`.
  - **Поток `4.5` (фатальный/нефатальный удар и перехват ракеты):** в живой `BattleSession` подтверждены мгновенное уничтожение корабля при фатальной силе удара, частичное снятие щитов при нефатальном ударе и перехват торпеды метеоритом до попадания во вражеский корабль (при `0` правок в `BattleCore` – прямое доказательство OCP).
  - **Детерминированный хронологический порядок столкновений:** все попадания метеорита по ракетам и кораблям за такт собираются в единый полиморфный список `ICollisionCandidate` и сортируются по `(TimeOfImpact ASC, TieBreakKind ASC, TargetId ASC)` – разрушение метеорита о корабль на более раннем `t` защищает ракету за ним, а при одновременном столкновении с ракетой и кораблём tie-breaker строго детерминирован; повторный перехват уже сбитой ракеты исключён множеством `interceptedMissiles`.
  - **100% Line (`1899/1899`), Branch (`518/518`) & Method (`443/443`) Coverage** (`Release`) по `SpaceBattle.Rules` (`29` тестов), сохранено `100%` по `BattleCore` (`2845/2845`, `101` тест) и `Contracts` (`373/373`, `31` тест), `0` предупреждений в `Release` (`EnforceCodeStyleInBuild=true`), все `14` архитектурных фитнес-тестов зелёные (`176/176` тестов по решению).
- **Тезисы для защиты:**
  - *Как метеориты используют CCD из `BattleCore` без правок в ядре?* `BattleSession` передаёт в `ITickPhaseContext` порт `ICollisionDetector`, `ShipTrajectories`, `MissileTrajectories`, а также контролируемые операции `QueueShipDamage` и `DeactivateMissile`; `MeteoriteEntity.CreateSweptCircle` формирует тот же `SweptCircle`, что позволяет метеоритам работать как внешний плагин в `RuleBus` с `0` строками изменений в `BattleCore`.
  - *Почему вылет метеорита за `SectorBounds` проверяется в конце `CollisionResolution`, а не сразу в `EnvironmentMovement`?* По той же причине защиты от туннелирования (`HS-7`), что и у ракет в `BattleSession`: быстрый метеорит может пересечь корабль или ракету на участке траектории до выхода за границу сектора, поэтому его отрезок `SweptCircle` обязан сначала пройти CCD.
  - *Как в `BoundaryMeteoriteSpawner` и `MeteoriteTickPhaseHook` удалось обойтись без `switch`?* Границы сектора описаны таблицей `BoundaryEdge[]` с делегатами расчёта точки и базовым внутренним углом, а фазы такта диспетчеризуются через словарь `Dictionary<TickPhase, Action<ITickPhaseContext>>`.

</details>

---

#### Шаг 11. Автопилот заправщика и защита от Deadlock (`SpaceBattle.Rules`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Поток `4.6` (Поиск цели, стыковка при `Dist <= R_dock`, перекачка порции топлива); **Hot Spot `HS-8`** (Deadlock стыковки с маневрирующей целью).
- **Проекты:** `SpaceBattle.Rules`, `tests/SpaceBattle.Rules.Tests`.
- **Что реализуется:**
  - Агрегат `RefuelerUnit` (запас топлива на борту, радиус стыковки `R_dock`, размер порции перекачки, состояние конечного автомата).
  - Стратегия выбора цели `IRefuelingTargetSelector` (поиск союзного корабля с низким уровнем топлива, исключая временно «остывающие» цели).
  - `RefuelerAutopilot` и плагин `RefuelerRulePlugin` (`ITickPhaseHook`):
    - Конечный автомат состояний `Idle → Approaching → Docking → Transferring → Cooldown` реализуется полиморфно через **State Pattern (`IRefuelerState`)** без ручных `switch` по enum-состояниям (`LEC05`, `LEC07`);
    - **Решение `HS-8` (защита от Deadlock):**
      - заправщик не блокирует манёвры цели (отсутствует взаимный lock);
      - если за `MaxApproachTicks` дистанция не сокращается до `R_dock` (цель активно маневрирует), попытка стыковки прерывается с переводом цели в короткий `Cooldown` и переключением на следующего кандидата;
      - детерминированный tie-breaking при равном приоритете целей (по `ShipId`).
  - Read Model `RefuelingServiceMonitor`, конфиги и доменные события заправщика с валидацией инвариантов, нормализацией UTC и полным JSON round-trip (`System.Text.Json`).
  - Unit-тесты: успешный цикл дозаправки, запрет перекачки при `Dist > R_dock`, выход из бесконечной погони за маневрирующим кораблём (`HS-8`).
- **Принципы и паттерны:** **State Pattern (Finite State Machine)**, **Strategy**, **Mediator** (координация `RefuelerUnit` и `ShipFuelTank`), **SRP**.
- **Критерий приёмки:** доказано тестами, что стыковка работает при `Dist <= R_dock` и не зависает на уклоняющейся цели (`HS-8`).
- **Рекомендуемый коммит:** `feat(rules): add refueler autopilot FSM with docking deadlock protection`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 11</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Rules/Refueling/`: `RefuelerId.cs`, `RefuelerStateKind.cs`, `RefuelerAbortReason.cs`, `RefuelerConfig.cs`, `RefuelingTargetCandidate.cs`, `RefuelerTelemetry.cs`, `RefuelerEvents.cs` (`RefuelerTargetAcquiredEvent`, `RefuelerMovedEvent`, `RefuelerDockedEvent`, `RefuelerFuelTransferredEvent`, `RefuelerApproachAbortedEvent`), `IRefuelingTargetSelector.cs`, `LowestFuelTargetSelector.cs`, `IRefuelerState.cs`, `RefuelerStepContext.cs`, `RefuelerStates.cs`, `RefuelerUnit.cs`, `RefuelingServiceMonitor.cs`, `RefuelerJsonConverters.cs` (`RefuelerIdJsonConverter`, `RefuelerConfigJsonConverter`, `RefuelingServiceMonitorJsonConverter`), `RefuelerAutopilot.cs`, `RefuelerTickPhaseHook.cs`, `RefuelerRulePlugin.cs`.
  - `tests/SpaceBattle.Rules.Tests/`: `RefuelerAutopilotTests.cs` (`7` тестовых наборов: инварианты `Dist <= R_dock`, выбор цели и tie-breaking, все переходы и отмены FSM, JSON round-trip, сквозной цикл дозаправки и сценарий `HS-8` в живой `BattleSession` совместно с `FuelRulePlugin`).
  - *Контроль OCP по Git-диффу:* ни один продакшен-файл в `SpaceBattle.Contracts`, `SpaceBattle.BattleCore` и ранее завершённых модулях `SpaceBattle.Rules` (`Bus`, `Commands`, `Scoping`, `Transactions`, `Resources`, `Meteorites`) не редактировался; в исполняемом коде `0` `switch`-выражений.
- **Применённые паттерны и принципы SOLID:**
  - **Polymorphic State Pattern (`IRefuelerState` + `RefuelerStates`):** конечный автомат `Idle → Approaching → Docking → Transferring → Cooldown` реализован 5 stateless-объектами состояний (`IdleRefuelerState`, `ApproachingRefuelerState`, `DockingRefuelerState`, `TransferringRefuelerState`, `CooldownRefuelerState`) с виртуальным вызовом `_state = _state.Execute(stepContext)` – полностью без `switch` по enum (`LEC05`, `LEC07`).
  - **Strategy (`IRefuelingTargetSelector`, `LowestFuelTargetSelector`):** детерминированный выбор союзной цели за один проход `O(N)` по приоритету `(FuelRatio ASC, Distance ASC, ShipId ASC)` с исключением «остывающих» целей.
  - **Mediator (`RefuelerAutopilot` + `RefuelerStepContext`):** координирует `RefuelerUnit` (в каноническом порядке `RefuelerId ASC`), союзную флотилию и `IShipFuelRegistry` (`ShipFuelTank.Refill(...)` + дренирование `FuelRefilledEvent`) без прямой связи с `FuelRulePlugin` (SRP + DIP).
  - **ISP & Plugin (`RefuelerRulePlugin : IRulePlugin`, `RefuelerTickPhaseHook`):** плагин реализует только `ITickPhaseHook` (`ActionInterceptor == null`, приоритет по умолчанию `40`, `rules.refueler`) с табличной диспетчеризацией фаз (`TickPhase.EnvironmentMovement`), гарантируя отсутствие блокировки манёвров кораблей.
  - **CQRS Read Model & JSON Round-Trip (`RefuelingServiceMonitor`, `RefuelerTelemetry`, `RefuelerConfig`, `RefuelerJsonConverters`):** неизменяемый канонический снимок состояния службы дозаправки с защитными `Array.AsReadOnly` обёртками, валидацией конструкторов, UTC-нормализацией событий и полной JSON-сериализуемостью (включая `JsonIgnoreCondition.WhenWritingDefault`).
- **Закрытые инварианты / риски:**
  - **Поток `4.6` (`Dist <= R_dock` и `FuelReserve >= 0`):** инвариант дистанции проверяется и на уровне конечного автомата (`DockingRefuelerState`, `TransferringRefuelerState`), и жёстко внутри агрегата `RefuelerUnit.TransferFuelTo(...)` (`Refueler.OutOfDockingRange`), исключая перекачку при `Dist > R_dock` и переполнение бака цели.
  - **Hot Spot `HS-8` (защита от Deadlock и Livelock стыковки):**
    1. заправщик не блокирует манёвры цели (`ActionInterceptor == null`);
    2. счётчик неудачных тиков сближения `ApproachTicksElapsed` **не сбрасывается** при срыве стыковки `Docking → Approaching`, исключая бесконечный пинг-понг livelock;
    3. при достижении `MaxApproachTicks` (или срыве `OutOfRange`) погоня прерывается (`RefuelerApproachAbortedEvent`), цель получает персональный `Cooldown`, и автопилот гарантированно переключается на следующего союзника (доказано в живой `BattleSession` с уклоняющимся перехватчиком и вторым союзником).
  - **100% Line (`2891/2891`), Branch (`822/822`) & Method (`638/638`) Coverage** (`Release`) по `SpaceBattle.Rules` (`36` тестов), сохранено `100%` по `BattleCore` (`2845/2845`, `101` тест) и `Contracts` (`373/373`, `31` тест), `0` предупреждений в `Release` (`EnforceCodeStyleInBuild=true`), все `14` архитектурных фитнес-тестов зелёные (`183/183` тестов по решению).
- **Тезисы для защиты:**
  - *Как в `RefuelerAutopilot` закрыт `HS-8` (и deadlock, и livelock)?* Заправщик не накладывает взаимную блокировку на манёвры цели (`ActionInterceptor == null`), ограничивает погоню `MaxApproachTicks` без сброса счётчика при срыве `Docking → Approaching` (защита от livelock «подпустил и отлетел»), а при таймауте переводит цель в персональный `Cooldown` (`_targetCooldownUntilTick`), позволяя селектору детерминированно переключиться на другого союзника.
  - *Почему `RefuelerUnit` не взаимодействует напрямую с `FuelRulePlugin`?* Чтобы соблюсти SRP и DIP (паттерн Mediator): оба плагина работают через общий порт `IShipFuelRegistry` / `ShipFuelTank` – подключение или отключение `RefuelerRulePlugin` не требует правок ни в `BattleCore`, ни в `FuelRulePlugin`.
  - *Зачем конечный автомат сделан через `IRefuelerState`, а не через `switch (StateKind)`?* Для соблюдения OCP и требований курса (`LEC05`, `LEC07`): каждое состояние инкапсулировано в отдельном классе со своей зоной ответственности, а добавление нового состояния (например, возврата на базу за топливом) не требует переписывать существующие состояния.

</details>

---

### Фаза 3. Контекст 5 – Турниры, рейтинг и лидерборд (`SpaceBattle.Tournament`)

#### Шаг 12. Профиль игрока, расчёт рейтинга, идемпотентность, анти-win-trading и `OrderedLock` Proxy (`SpaceBattle.Tournament`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `5.1` (Расчёт и применение рейтингов), `5.3` (Добровольная деактивация профиля); инварианты `R >= 100`, идемпотентность по `SessionId`, заморозка очков при выходе; **Hot Spot `HS-10`** (Win-trading и сговор).
- **Проекты:** `SpaceBattle.Tournament`, `tests/SpaceBattle.Tournament.Tests`.
- **Что реализуется:**
  - Value Object `Rating` (жёсткий инвариант `Value >= 100` с безопасным клампингом нижней границы).
  - Агрегат `PlayerProfile` (полиморфные переходы состояний `Active` / `DeactivationRequested` / `Deactivated` без ручных `switch`, заморозка очков, история матчей, валидируемые доменные события `PlayerRatingUpdatedEvent`, `DeactivationRequestedEvent`, `PlayerProfileDeactivatedEvent`).
  - Полный JSON round-trip (`System.Text.Json`) для `Rating`, `PlayerProfile`, `PlayerRatedMatchHistory` и доменных событий турнира.
  - Стратегия расчёта рейтинга `IRatingCalculator` + `EloRatingCalculator` (поддержка победы, поражения и ничьей).
  - Политика противодействия сговору `IAntiWinTradingPolicy` + `SlidingWindowAntiWinTradingPolicy` (**решение `HS-10`**: деградация коэффициента прироста при частых повторных боях одной пары оппонентов в окне времени и при подозрительно коротких «сливах» ниже порога тактов).
  - Порты репозиториев и адаптеры в памяти: `IPlayerProfileRepository`, `IProcessedSessionStore`, `IActiveBattleChecker` (порт границы с Контекстом 2/3).
  - **Deadlock-Free Synchronization Proxy (`OrderedLockProfileRepositoryProxy`):** оборачивает `IPlayerProfileRepository` и при атомарном обновлении пары игроков `(A, B)` всегда захватывает блокировки в строгом каноническом порядке `min(PlayerId) → max(PlayerId)` (нарушает 4-е условие Коффмана *Circular Wait*, математически исключая классический AB-BA deadlock при одновременном финише `A vs B` и `B vs A`).
  - Обработчик `BattleSessionCompletedHandler : IIntegrationEventConsumer<BattleSessionCompletedEvent>`:
    - проверка идемпотентности по `SessionId` (повторная доставка того же события не меняет рейтинг);
    - пропуск нерейтинговых матчей;
    - расчёт, валидация анти-сговора и потокобезопасное обновление пары профилей.
  - Сервис добровольной деактивации `PlayerDeactivationService` (если нет активного боя → деактивировать профиль и заморозить рейтинг; если есть активный бой → оставить запрос в ожидании).
  - Read Model: `PlayerRatedMatchHistory`.
  - Удаление шаблонного `src/SpaceBattle.Tournament/Class1.cs`, unit-тесты на все инварианты, `HS-10` и многопоточный стресс-тест против AB-BA deadlock с жёстким таймаутом.
- **Принципы и паттерны:** **Synchronization Proxy (Deadlock-Free Lock Ordering)**, **Value Object**, **Aggregate Root**, **Strategy**, **Idempotent Receiver**, **State**, **Ports & Adapters (Repository)**.
- **Критерий приёмки:** повторный приход `BattleSessionCompletedEvent` с тем же `SessionId` строго идемпотентен; рейтинг никогда не опускается ниже 100; сговор пары игроков демпфируется политикой `HS-10`; параллельные обновления `(A, B)` и `(B, A)` завершаются без дедлока.
- **Рекомендуемый коммит:** `feat(tournament): add player profile, idempotent Elo rating, anti-win-trading and deadlock-free proxy`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 12</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Tournament/Profiles/`: `Rating.cs`, `PlayerProfileStatus.cs`, `PlayerMatchOutcome.cs`, `PlayerRatedMatchEntry.cs`, `ProfileEvents.cs` (`PlayerRatingUpdatedEvent`, `DeactivationRequestedEvent`, `PlayerProfileDeactivatedEvent`), `IPlayerProfileState.cs`, `PlayerProfileStates.cs`, `PlayerProfile.cs`, `PlayerRatedMatchHistory.cs`, `ProfileJsonConverters.cs` (`RatingJsonConverter`, `PlayerProfileJsonConverter`, `PlayerRatedMatchHistoryJsonConverter`).
  - `src/SpaceBattle.Tournament/RatingSystem/`: `EloRatingConfig.cs`, `RatingCalculationModels.cs` (`RatingCalculationRequest`, `RatingCalculationResult`), `IRatingCalculator.cs`, `EloRatingCalculator.cs`, `AntiWinTradingConfig.cs`, `AntiWinTradingPolicy.cs` (`AntiWinTradingContext`, `AntiWinTradingEvaluation`, `IAntiWinTradingPolicy`, `SlidingWindowAntiWinTradingPolicy`), `RatingSystemJsonConverters.cs` (`EloRatingConfigJsonConverter`, `AntiWinTradingConfigJsonConverter`, `RatingCalculationRequestJsonConverter`).
  - `src/SpaceBattle.Tournament/Persistence/`: `IPlayerProfileRepository.cs`, `InMemoryPlayerProfileRepository.cs`, `OrderedLockProfileRepositoryProxy.cs`, `IProcessedSessionStore.cs`, `InMemoryProcessedSessionStore.cs`, `IActiveBattleChecker.cs`, `InMemoryActiveBattleChecker.cs`.
  - `src/SpaceBattle.Tournament/Services/`: `BattleSessionProcessingOutcome.cs`, `BattleSessionProcessingReport.cs`, `BattleSessionCompletedHandler.cs`, `PlayerDeactivationService.cs` (`PlayerDeactivationReport`, `PlayerDeactivationService`).
  - `tests/SpaceBattle.Tournament.Tests/`: `FixedTimeProvider.cs`, `PlayerProfileAndRatingTests.cs`, `RatingAndAntiWinTradingTests.cs`, `PersistenceAndOrderedLockProxyTests.cs`, `TournamentServicesTests.cs` (`16` тестовых наборов, включая JSON round-trip с `JsonIgnoreCondition.WhenWritingDefault` и многопоточные AB-BA стресс-тесты с таймаутом).
  - Удалены шаблонные файлы `src/SpaceBattle.Tournament/Class1.cs` и `tests/SpaceBattle.Tournament.Tests/UnitTest1.cs`.
  - *Контроль OCP и границ контекстов:* ни один продакшен-файл в `SpaceBattle.Contracts`, `SpaceBattle.BattleCore`, `SpaceBattle.Rules` и `SpaceBattle.App` не редактировался; `SpaceBattle.Tournament` зависит строго только от `SpaceBattle.Contracts`; в коде `0` `switch`-выражений.
- **Применённые паттерны и принципы SOLID:**
  - **Value Object + Invariant Protection (`Rating`, `EloRatingConfig`, `AntiWinTradingConfig`):** `Rating` гарантирует нижнюю границу `Value >= 100`, защищён от 32-битного переполнения в `ApplyDelta` через `long`-арифметику и отклоняет неинициализированное `default(Rating)` при вычислениях и JSON-сериализации.
  - **Polymorphic State Pattern (`IPlayerProfileState`, `PlayerProfileStates`, `PlayerProfile`):** жизненный цикл `Active → DeactivationRequested → Deactivated` (включая валидацию восстанавливаемых инвариантов `Restore`) реализован stateless-объектами состояний и словарём `ByStatus` без единого `switch`; в состоянии `Deactivated` рейтинг заморожен (`FrozenRating == CurrentRating`), а любые попытки обновления рейтинга или повторной деактивации возвращают `DomainResult.Failure`.
  - **Strategy (`IRatingCalculator` / `EloRatingCalculator`, `IAntiWinTradingPolicy` / `SlidingWindowAntiWinTradingPolicy`):** расчёт Эло (победа, поражение, ничья через словарь `OutcomeScorers` без `switch` с защитой от `NaN`/`Infinity` на экстремальных разрывах рейтингов) и политика анти-сговора `HS-10` изолированы за узкими интерфейсами и легко заменяемы без правки обработчика (**OCP**, **DIP**).
  - **Deadlock-Free Synchronization Proxy (`OrderedLockProfileRepositoryProxy : IPlayerProfileRepository`):** оборачивает чистый однопоточный `InMemoryPlayerProfileRepository` (**SRP**, **LSP**) и при обновлении пары игроков `(A, B)` всегда захватывает `.NET 10` `System.Threading.Lock` в строгом каноническом порядке `min(PlayerId) → max(PlayerId)` с листовым `_storageLock` строго ниже уровня блокировок игроков; внутренний `ScopedLockedRepository` запрещает доступ к незаблокированным игрокам и вложенные `ExecuteAtomic`/`ExecutePairAtomic`, математически разрушая 4-е условие Коффмана (*Circular Wait*).
  - **Idempotent Receiver + Ports & Adapters (`BattleSessionCompletedHandler`, `PlayerDeactivationService`, `IProcessedSessionStore`, `IActiveBattleChecker`):** двойная проверка идемпотентности по `SessionId` (fast-path вне лока + атомарная проверка истории профиля и `TryMarkProcessed` под каноническим локом пары); `PlayerDeactivationService` опрашивает внешний порт `IActiveBattleChecker` строго *вне* блокировки репозитория, исключая обратные вызовы под локом.
  - **CQRS Read Model & JSON Round-Trip (`PlayerRatedMatchHistory`, `ProfileJsonConverters`, `RatingSystemJsonConverters`):** канонически упорядоченная проекция `(OccurredAtUtc ASC, SessionId ASC)` с подсчётом `Wins`/`Losses`/`Draws`, защитными `Array.AsReadOnly(...)` обёртками, UTC-нормализацией событий и полным валидируемым JSON round-trip (включая `JsonIgnoreCondition.WhenWritingDefault`).
- **Закрытые инварианты / риски:**
  - **Поток `5.1` (`R >= 100` и идемпотентность):** рейтинг не опускается ниже `100` при любом отрицательном дельта-шаге; повторная доставка `BattleSessionCompletedEvent` с тем же `SessionId` (включая конкурентные дубли и холодный `IProcessedSessionStore`) строго идемпотентна; нерейтинговые бои пропускаются без побочных эффектов.
  - **Hot Spot `HS-10` (Win-trading и сговор):** `SlidingWindowAntiWinTradingPolicy` применяет ступенчатую экспоненциальную деградацию коэффициента прироста (`1.0 → 0.5 → 0.25 → ... → 0.0`) при превышении лимита повторных боёв пары в скользящем окне (с автоматическим сбросом после выхода старых матчей из окна) и штрафует подозрительно короткие «сливы» (`TotalTicks < MinimumCredibleTicks`), мультипликативно комбинируя оба фактора.
  - **Поток `5.3` (Добровольная деактивация и заморозка очков):** при отсутствии активного боя профиль сразу переходит в `Deactivated` с заморозкой `FrozenRating`; при наличии активного боя переходит в `DeactivationRequested`, позволяет корректно рассчитать текущий бой и финализирует деактивацию после его окончания; замороженный профиль не изменяется при поздних событиях.
  - **AB-BA Deadlock Freedom:** доказано двумя многопоточными стресс-тестами с `Barrier` и жёстким таймаутом (`10 с`) – конкурентные пары `(A, B)` и `(B, A)`, параллельные `(C, D)`, чтения `GetAll()` и дублирующие доставки `BattleSessionCompletedEvent` завершаются без дедлоков, потерь матчей и нарушений идемпотентности.
  - **100% Line (`1464/1464`), Branch (`436/436`) & Method (`259/259`) Coverage** (`Release`) по `SpaceBattle.Tournament` (`16` тестов); сохранено `100%` по `Contracts` (`373/373`, `31` тест), `BattleCore` (`3374/3374`, `108` тестов) и `Rules` (`3264/3264`, `37` тестов), `0` предупреждений в `Release`, все `14` архитектурных фитнес-тестов зелёные (`206/206` тестов по решению).
- **Тезисы для защиты:**
  - *Как `OrderedLockProfileRepositoryProxy` математически гарантирует отсутствие AB-BA deadlock?* Все блокировки выстроены в строгий глобальный порядок `PlayerLock(min(A, B)) < PlayerLock(max(A, B)) < _storageLock`, а `ScopedLockedRepository` программно запрещает вложенные `ExecuteAtomic`/`ExecutePairAtomic` и обращение к незаблокированным игрокам – граф ожидания ацикличен (нарушено 4-е условие Коффмана *Circular Wait*), при этом `InMemoryPlayerProfileRepository` остаётся однопоточным (**SRP**).
  - *Как решён `HS-10` без отдельного изменяемого кэша истории пар?* `SlidingWindowAntiWinTradingPolicy` является полностью stateless-стратегией, читающей историю матчей прямо из уже заблокированного `PlayerProfile.MatchHistory`: внутри скользящего окна `WindowDuration` подсчитываются матчи конкретной пары оппонентов (с симметричной разностью времени для устойчивости к рассинхронизации доставки), что исключает утечки памяти, рассинхрон состояния и дополнительные блокировки.
  - *Почему `PlayerDeactivationService` вызывает `IActiveBattleChecker.HasActiveBattle(...)` до входа в `ExecuteAtomic`?* Чтобы не удерживать блокировки репозитория Контекста 5 во время вызова внешнего граничного порта Контекста 2/3 – это базовое правило deadlock-free проектирования, исключающее инверсию порядка блокировок между контекстами.

</details>

---

#### Шаг 13. Сезонный лидерборд, `DeadlockFreeLeaderboardProxy` и закрытие сезона (`SpaceBattle.Tournament`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** Потоки `5.2` (Пересчёт турнирной таблицы и `Top-100 Leaderboard`), `5.4` (Завершение сезона администратором и фиксация рангов); **Hot Spot `HS-11`** (конкурентные блокировки лидерборда при массовом финише).
- **Проекты:** `SpaceBattle.Tournament`, `tests/SpaceBattle.Tournament.Tests`.
- **Что реализуется:**
  - Чистый однопоточный агрегат `SeasonLeaderboard : ISeasonLeaderboard` (идентификатор `SeasonId`, состояние `Open` / `Closed`, версия `Version`, детерминированная сортировка по рейтингу + tie-breaker по `PlayerId`, заморозка рангов деактивированных по правилам сезона) – без единого `lock` внутри (соблюдение **SRP**).
  - **Deadlock-Free Synchronization / Caching Proxy (`DeadlockFreeLeaderboardProxy : ISeasonLeaderboard`) – прямое решение `HS-11`:**
    - **Lock-free чтения (`CQRS` в памяти):** читатели `Top-100 Leaderboard` получают неизменяемый снимок (`ImmutableArray` snapshot) через `Volatile.Read` за `O(1)` без блокировок;
    - **Плоский `System.Threading.Lock` (.NET 10) без вложенности:** на запись берётся ровно один короткий lock без рекурсивных захватов;
    - **Запрет внешних вызовов под блокировкой:** публикация событий и вызов `IAnalyticsExporter` (`ClickHouse`) выполняются строго *после* освобождения блокировки (исключает обратные вызовы и дедлоки с внешними сервисами).
  - Завершение сезона (`CloseSeason(SeasonId)`): создание неизменяемого JSON-сериализуемого снимка итоговых рангов (`SeasonFinalStandings` – Memento/Snapshot), публикация валидируемого `SeasonClosedEvent`, запрет дальнейших обновлений в закрытом сезоне.
  - Порт внешней аналитики `IAnalyticsExporter` (абстракция `ClickHouse Analytics` с `InMemoryAnalyticsExporter`).
  - Конкурентный стресс-тест с жёстким таймаутом: `N` параллельных `Task`-ов одновременно завершают матчи и читают `Top-100` → ни одно обновление не потеряно, дедлоков нет, закрытый сезон полностью иммутабелен.
- **Принципы и паттерны:** **Synchronization & Caching Proxy (Deadlock-Free)**, **CQRS (Immutable Read Model Snapshot)**, **Memento / Snapshot**, **Ports & Adapters**, **SRP**, **LSP**.
- **Критерий приёмки:** многопоточный тест массового финиша (`HS-11`) стабильно зелёный без дедлоков; закрытый сезон полностью иммутабелен.
- **Рекомендуемый коммит:** `feat(tournament): add season leaderboard, deadlock-free synchronization proxy and season closure`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 13</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.Tournament/Leaderboard/`: `SeasonStatus.cs`, `LeaderboardEntry.cs`, `LeaderboardSnapshot.cs`, `SeasonFinalStandings.cs`, `LeaderboardEvents.cs` (`LeaderboardRecalculatedEvent`, `SeasonClosedEvent`), `LeaderboardJsonConverters.cs` (`LeaderboardSnapshotJsonConverter`, `SeasonFinalStandingsJsonConverter`), `ISeasonLeaderboard.cs`, `ISeasonLeaderboardState.cs`, `SeasonLeaderboardStates.cs`, `SeasonLeaderboard.cs`, `ILeaderboardEventSink.cs`, `InMemoryLeaderboardEventSink.cs`, `DeadlockFreeLeaderboardProxy.cs`.
  - `src/SpaceBattle.Tournament/Analytics/`: `IAnalyticsExporter.cs`, `InMemoryAnalyticsExporter.cs`.
  - `tests/SpaceBattle.Tournament.Tests/`: `SeasonLeaderboardTests.cs`, `DeadlockFreeLeaderboardProxyTests.cs` (`6` новых наборов тестов, включая `HS-11` многопоточный стресс-тест, гонку закрытия сезона, re-entrant callback-тест, JSON round-trip и сквозную интеграцию с Шагом 12); в существующих стресс-тестах Шага 12 (`PersistenceAndOrderedLockProxyTests.cs`, `TournamentServicesTests.cs`) `Barrier`-воркеры переведены с `Task.Run` на `TaskCreationOptions.LongRunning` для исключения ThreadPool starvation при параллельном запуске всех наборов тестов.
  - *Контроль OCP и границ контекстов:* ни один продакшен-файл в `SpaceBattle.Contracts`, `SpaceBattle.BattleCore`, `SpaceBattle.Rules`, `SpaceBattle.App` и ранее завершённых модулях Шага 12 (`Profiles`, `RatingSystem`, `Persistence`, `Services`) не редактировался; `SpaceBattle.Tournament` зависит строго только от `SpaceBattle.Contracts`; в коде `0` `switch`-выражений.
- **Применённые паттерны и принципы SOLID:**
  - **Single-Threaded Aggregate + Polymorphic State (`SeasonLeaderboard : ISeasonLeaderboard`, `ISeasonLeaderboardState`, `SeasonLeaderboardStates`):** чистый однопоточный агрегат без единого `lock`/`Volatile` внутри (**SRP**), управляющий жизненным циклом `Open → Closed` через stateless-объекты состояний без `switch`; поддерживает детерминированную сортировку `(Rating DESC, PlayerId ASC)` и заморозку рангов деактивированных игроков (`FreezeDeactivatedPlayer` + запрет перезаписи `SeasonLeaderboard.PlayerRatingFrozen`).
  - **Deadlock-Free Synchronization & Caching Proxy (`DeadlockFreeLeaderboardProxy : ISeasonLeaderboard`) – решение `HS-11`:** реализует тот же интерфейс `ISeasonLeaderboard` (**LSP**), хранит единый иммутабельный объект `CachedReadState` (`LeaderboardSnapshot` c `ImmutableArray<LeaderboardEntry>`, `AllEntries`, `ImmutableDictionary<PlayerId, LeaderboardEntry>` и `SeasonFinalStandings?`), публикуемый через `Volatile.Write` и читаемый абсолютно без блокировок за `O(1)` через `Volatile.Read`; на запись захватывается ровно один плоский не-вложенный `.NET 10` `System.Threading.Lock`, а вызовы внешних портов `IAnalyticsExporter` и `ILeaderboardEventSink` выполняются строго *после* освобождения блокировки.
  - **CQRS Read Model & Memento / Snapshot (`LeaderboardSnapshot`, `SeasonFinalStandings`):** `GetTop100Snapshot()` возвращает неизменяемый снимок `Top-100`, а `CloseSeason(SeasonId)` фиксирует неизменяемый JSON-сериализуемый Memento итоговых рангов `SeasonFinalStandings` с валидацией канонического порядка и непрерывности рангов `1..N`.
  - **Ports & Adapters (`IAnalyticsExporter` / `InMemoryAnalyticsExporter`, `ILeaderboardEventSink` / `InMemoryLeaderboardEventSink`):** абстрагируют внешнюю аналитику (`ClickHouse Analytics`) и публикацию доменных событий с защитными `Array.AsReadOnly(...)` обёртками.
- **Закрытые инварианты / риски:**
  - **Поток `5.2` (Детерминированный `Top-100` и заморозка деактивированных):** равенство рейтингов всегда разрешается по `PlayerId ASC`; при `> 100` игроках снимок усекается ровно до `100` с сохранением точного `TotalPlayers`; деактивированный игрок фиксирует очки и не может быть перезаписан активным обновлением.
  - **Поток `5.4` (Закрытие сезона и полная иммутабельность):** `CloseSeason` проверяет совпадение `SeasonId`, публикует `SeasonClosedEvent` (с валидируемой консистентностью чемпиона при пустом и непустом сезоне), экспортирует `SeasonFinalStandings` и переводит агрегат в `Closed`, отклоняя любые последующие мутации и повторное закрытие (`SeasonLeaderboard.SeasonClosed`, `SeasonLeaderboard.AlreadyClosed`).
  - **Hot Spot `HS-11` (Массовый финиш и защита от дедлоков):** доказано конкурентным стресс-тестом с `Barrier` (`6` параллельных писателей на `120` игроков + `4` lock-free читателя `Top-100` + конкурентная гонка `CloseSeason` из `4` потоков) и тестом синхронного re-entrant обратного вызова из `IAnalyticsExporter` / `ILeaderboardEventSink` обратно в `DeadlockFreeLeaderboardProxy`: `0` потерянных обновлений (`Version` сходится точно), `0` дедлоков, ровно один успешный `CloseSeason`.
  - **100% Line (`2111/2111`), Branch (`608/608`) & Method (`382/382`) Coverage** (`Release`) по `SpaceBattle.Tournament` (`22` теста); сохранено `100%` по `Contracts` (`373/373`, `31` тест), `BattleCore` (`3374/3374`, `108` тестов) и `Rules` (`3264/3264`, `37` тестов), `0` предупреждений в `Release`, все `14` архитектурных фитнес-тестов зелёные (`212/212` тестов по решению).
- **Тезисы для защиты:**
  - *Почему в `DeadlockFreeLeaderboardProxy` невозможен deadlock даже при синхронных обратных вызовах из `ClickHouse`/`IAnalyticsExporter`?* Блокировка `_writeLock` строго плоская (не вложенная) и охватывает только чистое in-memory обновление `SeasonLeaderboard` и атомарную публикацию ссылки `Volatile.Write(ref _readState, ...)`; вызовы `IAnalyticsExporter` и `ILeaderboardEventSink` происходят *после* выхода из `using (_writeLock.EnterScope())` (доказано re-entrant тестом).
  - *Как достигается согласованность lock-free чтений без блокировок?* Все читаемые структуры (`Top100Snapshot`, `AllEntries`, `EntriesByPlayer`, `FinalStandings`, а значит и `Status` с `Version`) упакованы в один неизменяемый объект `CachedReadState` и подменяются атомарно через `Volatile.Write`/`Volatile.Read`, поэтому ни один читатель не может увидеть «разорванное» состояние между версией, статусом и списком рангов.
  - *Зачем разделять `SeasonLeaderboard` и `DeadlockFreeLeaderboardProxy`?* По **SRP** и **LSP**: бизнес-логика сортировки, заморозки деактивированных и закрытия сезона тестируется и развивается в чистом однопоточном агрегате, а конкурентная синхронизация, кэширование `Top-100` и интеграция с внешними портами изолированы в прозрачном Proxy поверх общего интерфейса `ISeasonLeaderboard`.

</details>

---

### Фаза 4. Многопоточное исполнение и перенос сессии между потоками

#### Шаг 14. Воркеры исполнения, паттерн State и перенос игры на другой поток (`SpaceBattle.BattleCore` / `Execution`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** требование архитектуры – бесшовный перенос активной игровой сессии (`BattleSession` + подключённый через DIP `IRuleExecutionPipeline`) на другой поток во время боя без потери тиков, гонок данных и дедлоков.
- **Проекты:** `SpaceBattle.BattleCore` (пространство имён `Execution`, строго через абстракции `BattleCore` без зависимости на `SpaceBattle.Rules` – проверяется `Architecture.Tests`), `tests/SpaceBattle.BattleCore.Tests`.
- **Что реализуется:**
  - Разделённые узкие ISP-интерфейсы очередей (`IMessageQueueWriter<T>` только на запись для Endpoint и `IMessageQueueReader<T>` только на чтение для воркера, `LEC05`), при этом внутренние очереди игр – обычные непотокобезопасные `Queue<T>`.
  - Интерфейс `IBattleSessionRunner`, обёртка игры как актора-команды с квантом времени / бюджетом сообщений за слот планировщика (`LEC04`, `LEC05`, `PRAC05`) и выделенный рабочий поток `BattleWorker` с потокобезопасной входной очередью (`BlockingCollection<IWorkerTask>` / `Channel<IWorkerTask>`).
  - **Паттерн State (`IWorkerState`)** для цикла рабочего потока (без `switch`):
    - `RunningState` – штатное исполнение тиков/команд сессии на своём потоке (`Environment.CurrentManagedThreadId`);
    - `MoveToState` – перенаправление задач мигрируемой сессии в очередь целевого `BattleWorker`;
    - `SoftStopState` – корректная остановка после доработки очереди и дренажа (в т.ч. при динамическом **уменьшении** числа рабочих потоков – эвакуация всех игр потока на оставшиеся воркеры);
    - `HardStopState` – немедленная остановка рабочего потока.
  - **Active Object / Deadlock-Free Proxy (`BattleSessionExecutionProxy : IBattleSessionRunner`):**
    - все операции (`StepTickAsync`, `SubmitCommandAsync`, `GetSnapshotAsync`, `MigrateToAsync(targetWorker)`) ставятся в очередь текущего потока-владельца (принцип *Thread Confinement* – никаких вложенных `lock` внутри `BattleCore`/`Rules`, дедлок и livelock исключены);
    - `MigrateToAsync(targetWorker)` помещает в очередь `WorkerA` барьерную команду переноса → `WorkerA` дорабатывает текущий такт, атомарно передаёт владение на `WorkerB` (с гарантией happens-before через потокобезопасную очередь), оставляет временный `GameProxy` с явной защитой от deadlock/livelock при переполненных очередях и встречной миграции `WorkerA ↔ WorkerB` (неблокирующая пересылка / буфер-ретранслятор + проверка серверного номера тика/поколения и лимит хопов / обновление маршрута) и фиксирует событие `BattleSessionMigratedEvent(SessionId, FromThreadId, ToThreadId, AtTick)`.
  - **Требования акторного сервера из курса ООАиП (`LEC04`, `LEC05`, `PRAC03`, `PRAC05`, `PRAC06`):**
    - справедливый кооперативный планировщик (`Scheduler`: разделение активных и ожидающих игр, пачечная вычитка входной очереди не 1-к-1 с запуском игры, таймаут закрытия сиротливых игр);
    - динамическое масштабирование рабочих потоков **вверх и вниз** (добавление воркера и эвакуация игр со снимаемого воркера без потери сообщений);
    - корректный останов и **JSON-снимок состояния сервера и игр** (Endpoint отбрасывает пользовательские сообщения, пропуская служебную команду «снять JSON-снимок и остановиться»; в снимок сохраняются состояния игр **и необработанные сообщения из очередей**; сквозной тест восстановления нового экземпляра сервера из JSON с идентичным финалом боя);
    - нагрузочный тест (1 поток vs несколько потоков с активной миграцией и прокси).
  - Автоматические многопоточные тесты:
    - доказанная смена `ManagedThreadId` до и после миграции;
    - **100% детерминизм после переноса:** финал и история тиков боя с переносом на середине полностью совпадают с эталонным боем на одном потоке при том же `seed`;
    - стресс-тест многократных переносов `WorkerA ↔ WorkerB` с жёстким таймаутом (отсутствие дедлоков и потерянных команд).
- **Принципы и паттерны:** **Active Object / Deadlock-Free Proxy**, **State Pattern (`Running` / `MoveTo` / `SoftStop` / `HardStop`)**, **Command Queue**, **Thread Confinement**, **SRP**, **DIP** (без Singleton – воркеры создаются явно).
- **Критерий приёмки:** тесты доказывают реальную смену потока выполнения, отсутствие дедлоков и полную побайтовую/потиковую идентичность симуляции до и после переноса.
- **Рекомендуемый коммит:** `feat(core): add worker thread execution, state machine and deadlock-free session migration proxy`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 14</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.BattleCore/Execution/`: `MessageQueues.cs` (`IMessageQueueWriter<T>`, `IMessageQueueReader<T>`, `SingleThreadMailbox<T>`), `WorkerMailbox.cs` (`WorkerMailbox<T>`), `ExecutionEvents.cs` (`BattleSessionMigratedEvent`), `GameActorMessages.cs` (`QueuedFleetCommand`, `IGameActorMessageTarget`, полиморфные сериализуемые `GameActorMessage`, `SubmitFleetCommandMessage`, `AdvanceTickMessage`), `QueuedBotCommandSource.cs`, `ExecutionSnapshots.cs` (`ExecutedTickCommands`, `GameExecutionSnapshot`, `ServerExecutionSnapshot`), `GameActor.cs`, `WorkerScheduler.cs`, `WorkerOptions.cs`, `WorkerStateKind.cs`, `IWorkerTask.cs` (`IWorkerTask`, `ISessionWorkerTask`, `IWorkerExecutionContext`), `GameMigrationProxy.cs`, `IWorkerState.cs`, `WorkerStates.cs` (`RunningWorkerState`, `MoveToWorkerState`, `SoftStopWorkerState`, `HardStopWorkerState`), `BattleWorker.cs` (`BattleWorker`, `AcceptMigratedGameTask`), `IBattleSessionRunner.cs`, `BattleSessionExecutionProxy.cs`, `BattleExecutionServer.cs` (`RestoredBattleSessionRegistration`, `BattleExecutionServer`).
  - `tests/SpaceBattle.BattleCore.Tests/Execution/`: `ExecutionPrimitivesAndSchedulerTests.cs`, `WorkerAndMigrationTests.cs`, `ExecutionServerSnapshotAndLoadTests.cs` (`10` новых тестовых наборов: ISP-очереди, планировщик, состояния воркера, реальная смена `ManagedThreadId`, 100% битовая детерминированность при миграции, стресс-тест встречных переносов `WorkerA ↔ WorkerB`, динамическое масштабирование вверх/вниз с эвакуацией, graceful shutdown + JSON-снимок/восстановление и нагрузочный тест 1 поток vs 3 потока).
  - *Контроль OCP и границ контекстов:* ни один продакшен-файл в `SpaceBattle.Contracts`, `SpaceBattle.Rules`, `SpaceBattle.Tournament`, `SpaceBattle.App` и ранее завершённых папках `SpaceBattle.BattleCore` (`Primitives`, `Catalogs`, `Entities`, `Commands`, `Physics`, `Damage`, `Policies`, `Extensions`, `Session`, `Randomness`) не редактировался – вся подсистема исполнения добавлена строго новыми файлами в `SpaceBattle.BattleCore/Execution/`; в коде `0` `switch`-выражений.
- **Применённые паттерны и принципы SOLID:**
  - **ISP + Thread Confinement (`IMessageQueueWriter<T>`, `IMessageQueueReader<T>`, `SingleThreadMailbox<T>`, `WorkerMailbox<T>`):** разделены интерфейсы записи (для Endpoint/продюсеров) и чтения (для воркера/планировщика) (`LEC05`); внутренние очереди игр и флотилий (`GameActor`, `QueuedBotCommandSource`) работают на обычной непотокобезопасной `Queue<T>` без объектов синхронизации ОС, а `WorkerMailbox<T>` на `Monitor.Wait`/`Monitor.Pulse` обеспечивает пробуждение без busy-spin и неблокирующее обнаружение переполнения.
  - **Polymorphic State Pattern (`IWorkerState`, `WorkerStates`, `BattleWorker`):** цикл рабочего потока `Running` / `MoveTo` / `SoftStop` (с опциональной эвакуацией игр) / `HardStop` реализован без единого `switch` по канонической схеме курса (`LEC05`, `PRAC05`): возврат `null` из `ProcessIteration` завершает поток; `HardStop` защищён атомарным latch-флагом `_hardStopRequested`, который не может быть перезаписан штатным переходом.
  - **Fair Cooperative Scheduler (`WorkerScheduler`):** разделяет активные (`_activeQueue`) и ожидающие (`_waitingGames`) игры, исполняет игры с бюджетом сообщений на квант (`MaxMessagesPerQuantum`), отделяет пачечную вычитку входной очереди (`MaxInputBatchSize`) от запуска квантов (`LEC04`, `LEC05`) и закрывает сиротливые игры по таймауту неактивности `OrphanIdleTimeout` через инъектируемый `TimeProvider`.
  - **Active Object / Deadlock-Free Proxy + Forwarding Proxy (`BattleSessionExecutionProxy : IBattleSessionRunner`, `GameMigrationProxy`):** все операции сессии (`StepTickAsync`, `SubmitCommandAsync`, `GetSnapshotAsync`, `MigrateToAsync`, `DrainMigrationEventsAsync`) маршалятся на поток-владелец без вложенных блокировок; `MigrateToAsync` атомарно передаёт владение `GameActor` через FIFO-очередь целевого воркера (гарантия happens-before), оставляет на старом воркере `GameMigrationProxy` с неблокирующим локальным `_outboundRelays`-буфером (строгий FIFO, защита от deadlock при заполненных очередях и встречной миграции `WorkerA ↔ WorkerB`), path-compression резолвером владельца и лимитом хопов `MaxForwardingHops` (защита от livelock), а также фиксирует валидируемое событие `BattleSessionMigratedEvent`.
  - **Dynamic Scaling & Memento JSON Snapshot (`BattleExecutionServer`, `ServerExecutionSnapshot`, `GameExecutionSnapshot`, `RestoredBattleSessionRegistration`):** `AddWorker` / `RemoveWorkerAsync` динамически масштабируют пул потоков вверх и вниз с автоматической эвакуацией игр и барьером подтверждения смены владельца; при `CaptureSnapshotAndShutdownAsync()` Endpoint мгновенно отбрасывает пользовательские сообщения (`ExecutionServer.ShuttingDown`), замораживает планирование игр, снимает JSON-снимок состояния игр вместе с необработанными `PendingMessages` и `PendingFleetCommands` и мягко останавливает воркеры; `RestoreFromSnapshotAsync` детерминированно поднимает новый экземпляр сервера из JSON с точным воспроизведением финала боя.
- **Закрытые инварианты / риски:**
  - **Доказанная смена потока и 100% детерминизм:** сквозной тест с ракетами и внешними командами фиксирует реальную смену `Environment.CurrentManagedThreadId` (`Worker-1 → Worker-2 → Worker-1`) и доказывает полную потиковую идентичность `SectorRadarSnapshot`, координат, щитов, корпуса, ракет и исхода боя по сравнению с эталонным однопоточным `BattleSession` при том же `seed`.
  - **Отсутствие deadlock и livelock при встречной миграции:** стресс-тест `WorkerA ↔ WorkerB` с жёстким таймаутом (`10 с`) и ограниченной очередью (`capacity = 4`), тест переполненного relay-буфера (`capacity = 1`–`2`), тест пересылки устаревших задач через `GameMigrationProxy` и тест отмены всех типов задач при `HardStop` стабильно зелёные без зависаний и потерь тиков.
  - **Корректный останов и восстановление из JSON (`LEC05`):** сквозной тест `CaptureSnapshotAndShutdownAsync` → `JsonSerializer` (`JsonIgnoreCondition.WhenWritingDefault`) → `RestoreFromSnapshotAsync` доказывает сохранение необработанных сообщений очередей (`PendingMessages` + `PendingFleetCommands`) и побитово идентичный финал боя на новом экземпляре сервера.
  - **100% Line (`4666/4666`), Branch (`1444/1444`) & Method (`973/973`) Coverage** (`Release`) по `SpaceBattle.BattleCore` (`118` тестов); сохранено `100%` по `Contracts` (`373/373`, `31` тест), `Rules` (`3264/3264`, `37` тестов) и `Tournament` (`2111/2111`, `22` теста), `0` предупреждений в `Release`, все `14` архитектурных фитнес-тестов зелёные (`222/222` тестов по решению).
- **Тезисы для защиты:**
  - *Почему при встречной миграции `WorkerA ↔ WorkerB` с переполненными очередями не возникает deadlock?* Воркер никогда не блокируется на `TryEnqueue` в чужой `WorkerMailbox`: при заполнении целевой очереди `ForwardNonBlocking` помещает задачу в локальный однопоточный `_outboundRelays`-буфер и продолжает вычитывать собственную входную очередь, освобождая слоты для встречного воркера; строгий FIFO в `_outboundRelays` гарантирует, что последующие команды не обгонят `AcceptMigratedGameTask`, а `MaxForwardingHops` + обновление маршрута через `CurrentOwnerWorker` исключают livelock.
  - *Как обеспечивается 100% детерминизм и отсутствие гонок данных при переносе `BattleSession` между потоками?* `BattleSession` никогда не используется из двух потоков одновременно (Thread Confinement): барьерная команда `MigrateSessionTask` выполняется на потоке `WorkerA` строго *после* завершения текущего тика, удаляет `GameActor` из планировщика `WorkerA` и передаёт его через синхронизированный `WorkerMailbox` потока `WorkerB` (барьер памяти happens-before), поэтому `WorkerB` видит полностью согласованное состояние игры и `IRuleExecutionPipeline` без единого `lock` внутри ядра.
  - *Почему JSON-снимок и восстановление работают даже при подключённом `IRuleExecutionPipeline` без правок в `BattleSession`?* `GameExecutionSnapshot` сохраняет `BattleSessionConfig` (с `Seed`), `SectorRadarSnapshot`, историю внешних команд по тикам (`ExecutedCommands`) и необработанные очереди (`PendingMessages` и `PendingFleetCommands`): при восстановлении `RestoreFromSnapshotAsync` через DIP-делегат создаёт свежую сессию (с тем же `Seed` и плагинами), проигрывает тики `1..CurrentTick` и возвращает необработанные сообщения в очередь игры, сохраняя строгий OCP (`0` правок в `BattleSession`).

</details>

---

### Фаза 5. Интеграция, живая консольная демонстрация и материалы к защите

#### Шаг 15. Composition Root, живая 2D-демонстрация в консоли, мини-турнир и ADR (`SpaceBattle.App` + `docs/adr/`)
- **Статус:** `[x] Выполнен`
- **Покрытие Event Storming:** сквозная интеграция Контекстов `3 + 4 + 5`, перенос потока на лету, демонстрационные адаптеры границ `1, 2, 6` (без `Moq`).
- **Проекты:** `Directory.Packages.props`, `SpaceBattle.App`, `tests/SpaceBattle.Architecture.Tests` (интеграционная проверка), `docs/adr/`.
- **Что реализуется:**
  - Подключение `Microsoft.Extensions.DependencyInjection` и/или собственного IoC со скоупами (`ScopedRuleContainer` из Шага 8) и адаптерами (`PRAC02`, `PRAC04`) в `SpaceBattle.App` (единый **Composition Root** – без классического GoF Singleton); за IoC-стратегиями спрятаны как маршрутизация `SessionId → IMessageQueueWriter`, так и восстановление команд/игр из JSON-снимка (`LEC05`).
  - **Endpoint и интеграционная проверка по курсу (`LEC05`, `PRAC03`, `PRAC06`):** O(1)-роутинг входящих сообщений по `SessionId` + Rate Limiting + переключение Endpoint на отбрасывание пользовательских сообщений при служебном останове + синтетический нагрузочный тест Endpoint; сквозной интеграционный тест всей игры через детерминированных Proxy-агентов; поддержание актуальности `AGENTS.md` и `docs/adr/`.
  - Реализация `InMemoryIntegrationEventBus` в `App` – связывает `BattleSessionCompletedEvent` из `BattleCore` с `BattleSessionCompletedHandler` в `Tournament` без прямых зависимостей между модулями.
  - Живые демонстрационные адаптеры (без `Moq`):
    - Встроенные ИИ-стратегии (`HunterBot`, `KiterBot`, `SniperBot` – реализации `IBotCommandSource`) и опциональный `KeyboardBotCommandSource` (управление кораблём с клавиатуры – демонстрация **LSP + Adapter**).
    - **Анимированный консольный 2D-рендерер (`ConsoleBattleSpectator`):** отрисовка сектора в терминале (корабли `▲ ▶ ▼ ◀`, ракеты `*`, метеориты `O`, заправщик `R`, попадания `X`), панель телеметрии щитов/корпуса/топлива/БК, журнал `RuleBus`, отображение текущего `Worker` и `ThreadId`, пауза/пошаговый режим (`[Space]`) и перенос игры на другой поток прямо во время боя (`[M]`).
  - Интерактивное меню сценариев (через `TournamentDemoFacade`):
    1. Живой 2D-бой «Бот vs Бот» с переносом потока на лету (`Worker-1 → Worker-2`).
    2. Сравнение **OCP**: один и тот же бой с одинаковым `seed` без плагинов (`BattleCore`) и со всеми плагинами `RuleBus` (`Fuel`, `Ammo`, `Meteorites`, `Refueler`).
    3. Сквозной мини-турнир (включая параллельный финиш матчей через `OrderedLockProfileRepositoryProxy` и `DeadlockFreeLeaderboardProxy`): таблица `Top-100`, демонстрация идемпотентности по `SessionId`, добровольная деактивация игрока (`5.3`) и закрытие сезона с фиксацией рангов (`5.4`).
    4. Живая демонстрация **JSON-снимка → рестарта → продолжения боя** с того же тика (`LEC05`).
    5. *(Опционально)* Интерактивный бой «Человек vs Бот».
  - Краткие ADR-документы в `docs/adr/` по ключевым решениям (`HS-6`–`HS-11`, выбор модульного монолита, Deadlock-Free Proxy, миграция потока) и **сводная матрица «Паттерны GoF / принципы SOLID → конкретные классы проекта»** для быстрых ответов на защите (`PRAC05`, `PRAC06`, `LEC07`).
  - Финальная проверка `dotnet build`, `dotnet test`, `dotnet run --project src/SpaceBattle.App`.
- **Принципы и паттерны:** **Composition Root**, **Dependency Injection**, **Adapter**, **Facade**, **Event-Driven Modular Monolith**.
- **Критерий приёмки:** `dotnet run --project src/SpaceBattle.App` наглядно демонстрирует живой 2D-бой, перенос потока в реальном времени, работу плагинов и турнирный лидерборд; все unit- и архитектурные тесты зелёные.
- **Рекомендуемый коммит:** `feat(app): wire Composition Root, live 2D console battle demo, thread migration and ADRs`

<details>
<summary><strong>Отчёт по реализации (для защиты) – Шаг 15</strong></summary>

- **Созданные/изменённые файлы:**
  - `src/SpaceBattle.App/Composition/`: `SpaceBattleCompositionRoot.cs` (`RuleTelemetrySnapshot`, `RuleTelemetryObserverPlugin`, `BattleRuleTelemetryBundle`, `BattleSessionBlueprint`, `ISessionBlueprintRegistry`, `InMemorySessionBlueprintRegistry`, `AssembledBattleSetup`, `RoutedSessionHandle`, `SpaceBattleCompositionRoot` поверх `ScopedRuleContainer` + `ConcurrentRuleScope` + per-session `DictionaryRuleScope`, детерминированные SHA-256 `PlayerId`, без классического GoF Singleton и без мутабельных `static`-полей).
  - `src/SpaceBattle.App/Events/`: `InMemoryIntegrationEventBus.cs` (`InMemoryIntegrationEventBus : IIntegrationEventPublisher` с поддержкой отписки, `TournamentRatingAndLeaderboardConsumer : IIntegrationEventConsumer<BattleSessionCompletedEvent>` с сериализацией проекции рейтинга в лидерборд без TOCTOU-гонок).
  - `src/SpaceBattle.App/Endpoint/`: `BattleEndpointGateway.cs` (`IEndpointRateLimiter`, `ISessionQueueWriterResolver`, `IServerShutdownCoordinator`, `BattleExecutionServerShutdownAdapter`, `SlidingWindowRateLimiter` с очисткой неактивных корзин, `SessionMessageRouter`, `ProxyMessageQueueWriterAdapter`, `EndpointMetricsSnapshot`, `BattleEndpointGateway`).
  - `src/SpaceBattle.App/Bots/`: `BotStrategies.cs` (`HunterBot`, `KiterBot`, `SniperBot`, `ArenaAceBot`, `RealTimePilotCommandSource` с композицией `MacroBattleCommand`, `InteractiveCommandQueueBot`, `KeyboardBotCommandSource` с поддержкой EN/RU раскладок – детерминированные адаптеры `IBotCommandSource` без `Moq`).
  - `src/SpaceBattle.App/Presentation/`: `ConsoleBattleSpectator.cs` (компактный `<= 22`-строчный `2D`-рендерер сектора с чтением исключительно Thread-Confined `RuleTelemetrySnapshot` через `Volatile.Read`, гарантированным восстановлением курсора через `IDisposable`, телеметрией флотов, `RuleBus`, `WorkerId/ThreadId`, паузой и переносом потока на лету) и `WebCanvasBattleHost.cs` (локальный zero-dependency HTTP+SSE сервер `Defense Console` с 4 вкладками: 60 FPS HTML5 Canvas-арена с полноэкранным HUD, OCP-сравнение на одном `seed`, интерактивная панель Контекста `5` с мини-турниром, публикацией живых боёв Арены, проверкой идемпотентности, деактивацией `5.3` и закрытием сезона `5.4`, а также динамическое масштабирование воркеров с эвакуацией и живой JSON-снимок/восстановление `LEC05`).
  - `src/SpaceBattle.App/Demo/`: `TournamentDemoFacade.cs` (`LiveBattleMigrationSummary`, `MiniTournamentSummary`, `TournamentDemoFacade` со сценариями `1–6` поверх `_root.TimeProvider` без `DateTime.UtcNow`), `CoursePatternsShowcase.cs`, `CrossProcessMigrationRunner.cs`, `EndpointLoadBenchmark.cs` и `src/SpaceBattle.App/Program.cs` (интерактивное меню сценариев `1–7` + CLI-флаги `--auto`, `--play`, `--web`, `--bench`, `--export-snapshot`, `--import-snapshot`, `--two-process-demo`).
  - `tests/SpaceBattle.Architecture.Tests/`: `EndToEndIntegrationTests.cs` (проверка Composition Root и скоупов IoC, O(1)-роутинга Endpoint + Rate Limiting + очистки маршрутов + `ActiveBattleChecker` + graceful shutdown, синтетического нагрузочного теста Endpoint с проверкой исполнения воркерами, сквозной интеграции Контекстов `3 + 4 + 5`, OCP-сравнения, полного побайтового JSON-восстановления сессий и HTTP/SSE/WS E2E-проверки сценариев `WebCanvasBattleHost`).
  - `docs/adr/`: `0001-modular-monolith-and-bounded-contexts.md`, `0002-rulebus-ocp-plugins-and-conflict-resolution.md`, `0003-deadlock-free-synchronization-proxies.md`, `0004-thread-confinement-and-live-session-migration.md`, `0005-gof-solid-defense-matrix.md` (сводная матрица «GoF / SOLID → классы проекта»).
  - *Контроль OCP и границ контекстов:* базовая интеграция Шага 15 выполнена без правок доменных контекстов; последующие пакеты усиления `1–4` (см. ниже) точечно расширили геймплей Контекстов `3–5`, отказоустойчивость воркеров и набор паттернов `PRAC01–06`/`LEC05–07` при сохранении всех инвариантов границ контекстов: межконтекстная связь `3 → 5` работает исключительно через `InMemoryIntegrationEventBus` и `BattleSessionCompletedEvent`; в `src/` `0` исполняемых `switch`-конструкций, `0` мутабельных `static`-полей/коллекций и `0` обращений к `DateTime.UtcNow` в домене.
- **Применённые паттерны и принципы SOLID:**
  - **Composition Root + Scoped IoC (`SpaceBattleCompositionRoot`, `ScopedRuleContainer`, `ISessionBlueprintRegistry`):** единая явная точка сборки всех контекстов без GoF Singleton; за IoC-ключами и узкими DIP-интерфейсами скрыты как O(1)-резолвер маршрута `ISessionQueueWriterResolver` (`Endpoint.SessionQueueResolver`), так и стратегия точного восстановления любых сессий из JSON-снимка (`Execution.SnapshotSessionRestorer`, `LEC05`, `PRAC04`).
  - **Thread-Confined Observer Plugin (`RuleTelemetryObserverPlugin : IRulePlugin`):** исполняется на потоке-владельце `BattleWorker` в фазе `TickPhase.TickEnd` и публикует иммутабельный `RuleTelemetrySnapshot` через `Volatile.Write`, полностью исключая кросс-поточное чтение однопоточных структур `RuleBus`/`BattleSession` из UI.
  - **Gateway + Rate Limiter + Narrow Adapters (`BattleEndpointGateway`, `SlidingWindowRateLimiter`, `ProxyMessageQueueWriterAdapter`, `BattleExecutionServerShutdownAdapter`):** соблюдает **DIP** и **ISP**, различает ошибку IoC-резолва (`Endpoint.RouterResolutionFailed`) и отсутствие маршрута (`Endpoint.SessionRouteNotFound`), при служебном останове отбрасывает пользовательский трафик (`Endpoint.ShuttingDown`) и снимает JSON-снимок (`LEC05`, `PRAC03`).
  - **Publish-Subscribe (`InMemoryIntegrationEventBus`, `TournamentRatingAndLeaderboardConsumer`):** связывает завершение боя в `BattleCore` с идемпотентным обновлением рейтинга и лидерборда в `Tournament` без прямых ссылок и без TOCTOU-гонок.
  - **Strategy + Composite Command + Adapter + LSP (`HunterBot`, `KiterBot`, `SniperBot`, `ArenaAceBot`, `RealTimePilotCommandSource`, `KeyboardBotCommandSource`, `ConsoleBattleSpectator`):** полная взаимозаменяемость ИИ-стратегий и пользовательского ввода поверх `IBotCommandSource` (включая композицию манёвров через `MacroBattleCommand`), без проникновения `System.Console` в доменные сборки.
  - **Facade (`TournamentDemoFacade`):** объединяет демонстрационные сценарии (`живой 2D-бой + миграция потока`, `OCP-сравнение`, `сквозной мини-турнир`, `JSON-снимок → рестарт → продолжение боя`, `интерактивный режим`) в единый интерфейс.
- **Закрытые инварианты / риски:**
  - **Сквозная интеграция Контекстов `3 + 4 + 5`:** доказана прохождением полного мини-турнира через `BattleExecutionServer` (параллельная публикация результатов через `OrderedLockProfileRepositoryProxy` и `DeadlockFreeLeaderboardProxy`, пропуск дубля по `SessionId`, отслеживание активных боёв через `InMemoryActiveBattleChecker`, добровольная деактивация игрока `5.3` с заморозкой рейтинга, закрытие сезона `5.4` с экспортом `SeasonFinalStandings`).
  - **Endpoint + Rate Limiting + Load Test (`LEC05`, `PRAC03`, `PRAC06`):** синтетический многопоточный нагрузочный тест маршрутизирует и исполняет сообщения по `6` параллельным сессиям на `3` воркерах без дедлоков; скользящее окно лимита детерминированно блокирует и восстанавливает квоту по `TimeProvider`; `RoutedSessionHandle` освобождает маршруты при завершении; служебный останов сохраняет валидный JSON-снимок с полным битово идентичным рестартом (как с `RuleBus`, так и без плагинов).
  - **100% Line & Branch Coverage (`Release`) по всем доменным модулям** (`SpaceBattle.Contracts`, `SpaceBattle.BattleCore`, `SpaceBattle.Rules`, `SpaceBattle.Tournament`), `0` предупреждений в `Release`, `259/259` тестов (`28` архитектурных и сквозных E2E-тестов в `SpaceBattle.Architecture.Tests` + `132` `BattleCore` + `31` `Contracts` + `45` `Rules` + `23` `Tournament`) зелёные; CLI поддерживает `--auto`, `--play`, `--web`, `--bench`, `--export-snapshot`, `--import-snapshot`, `--two-process-demo`.
  - **Доработка по GitHub Issue #1 (`etyumentcev`, аудит на коммите `3c299b7`) и сквозному аудиту крупных файлов (`> 20 КБ`):**
    - *Применённые инструкции и ограничения:* `AGENTS.md` (границы контекстов, запрет Singleton/мутабельных `static`/исполняемых `switch`/ambient-часов, `Result` pattern, `TreatWarningsAsErrors=true`, `100%` Line & Branch Coverage), `docs/adr/0001`–`0005` и все 3 обязательных пункта GitHub Issue #1.
    - *Волна 1 — коммит `9816d91` (`fix(core,rules,tournament,app,docs): resolve issue #1 contracts and sync ADRs`):*
      - **P1 (очередь команд):** добавлен `BattleCommandSerialization.ValidateSerializable` (`FrozenSet<Type>` из `[JsonDerivedType]` на `IBattleCommand`, рекурсивная проверка `MacroBattleCommand`); отказ до помещения в `QueuedFleetCommand`, `SubmitFleetCommandMessage` и `GameActor.EnqueueFleetCommand` + тесты на отказ и эквивалентный JSON round-trip.
      - **P2 (контракт отката):** уточнена store-only семантика `TransactionalBattleCommand<TValue>` в XML-doc, `ADR-0002` и `ADR-0005` (не откатывает побочные эффекты `IBattleCommandContext`); `TransactionalStateStore.ExecuteAtomic` проверяет результаты `CommitTransaction`/`RollbackTransaction`; добавлен тест реального `MacroBattleCommand([MoveShip, Fail])` с проверкой отката store и сохранения `Move`.
      - **P2 (`DrainDomainEvents` / LSP):** убран скрытый дренаж `_inner.DrainDomainEvents()` из `DeadlockFreeLeaderboardProxy`; единственным владельцем выдачи событий остался вызывающий сервис (`TournamentRatingAndLeaderboardConsumer` публикует в `ILeaderboardEventSink` строго после снятия `_projectionLock`); добавлен общий LSP-контрактный тест для `SeasonLeaderboard` и `DeadlockFreeLeaderboardProxy`.
      - **Синхронизация документации:** `ADR-0001`..`0005`, `README.md` и `AGENTS.md` приведены в соответствие с кодом (`6` фаз `BattleSession`, `Rules` разрешённое подмножество `BattleCore`, replay вместо прямой десериализации полей, `/ws` API vs SSE UI).
    - *Волна 2 — коммит `0acb557` (`fix(core,app): harden BattleSession, BattleWorker, server shutdown/restore and live snapshot swap`):*
      - `BattleSession`: дренаж событий сущностей до вызова `AfterActionCommitted` + отдельный код `BattleSession.PostCommitHookException`; проверки `.Value` на политиках сенсоров/урона/победы и валидация `WinnerPlayerId` до перевода `Status = Completed`; хронологическая сортировка попаданий `scheduledHits` по `(TimeOfImpact ASC, MissileId ASC)`.
      - `BattleWorker` + `WorkerScheduler`: разделены слоты `_softStopRequested`/`_softStopEvacuationTarget` и `_pendingStateTransition` (исключена потеря `SoftStopAsync`), `finally` в `RunOneQuantum`, аварийная изоляция и закрытие mailbox в `RunThreadLoop`, `MarkClosed()` в `AcceptMigratedGameTask.Cancel`.
      - `BattleExecutionServer`: защита `_drainingWorkers` и ref-counted `_activeEvacuationTargets` в `RemoveWorkerAsync`/`RegisterGameAsync`/`CaptureSnapshotAndShutdownAsync`, откат `_reservedSessions` при ошибке `AttachAsync`, `SpinWait.SpinUntil` для `_inFlightSubmissions`, проверка переполнения/дублей/расхождения `RadarSnapshot` и `Dispose()` при ошибке в `RestoreFromSnapshotAsync`, беззнаковый остаток `_roundRobinCursor`.
      - `SpaceBattleCompositionRoot` + `WebCanvasBattleHost`: ограничение fallback-восстановления без blueprint строго на стандартные `2×2` дуэли; утилизация старого `_server`/`_routedHandle` в `HandleLiveSnapshotRestoreAsync` только после успешного восстановления нового.
    - *Волна 3 (точечно) — коммит `d25df37` (`fix(rules,app,arch): guard concurrent link cycles and harden static/switch fitness tests`):*
      - `LinkGraphLock` в `BridgeBattleCommand.ReplaceWith` и `SwapGraphLock` в `HotSwapProxyRuleScope.SwapTarget` (защита от конкурентных циклов `A ↔ B` при сохранении lock-free чтений) + стресс-тесты.
      - `ConsoleBattleSpectator` и `BoundaryMeteoriteSpawner` переведены на `ImmutableArray<T>`; в `DomainConventionsTests` исправлен разбор однострочных raw string `"""..."""` и многострочных `/* ... */` комментариев в детекторе `switch`, расширен запрет на мутабельные `static readonly T[]` и коллекции.
    - *Доводка по независимому read-only ревью `3c299b7..d117b80` (`fix(core,rules,app,docs): address independent review findings and verify Release 100%`):*
      - `BattleExecutionServer.RemoveWorkerAsync` переносит очистку `_drainingWorkers`/`_workers`/`_activeEvacuationTargets` и `Dispose()` в continuation `CompleteWorkerRemovalAsync` (не теряет воркер при отмене `WaitAsync`).
      - `BattleWorker.RunThreadLoop` добавляет backoff + порог `maxConsecutiveLoopFaults = 8` и выход при `HardStop` (исключён 100% CPU spin и зависание остановки при сохранении восстановления от единичных сбоев во время `SoftStop`).
      - `AcceptMigratedGameTask` отслеживает `_registered` (не закрывает живой зарегистрированный актёр при сбое после `RegisterGame`); `GameActor.IsClosed` переведён на `Volatile`.
      - `BattleSession`: датчики проверяются и буферизуются *до* `TickStart`; `ApplyBatchedShipDamage` считает урон всех кораблей до мутаций; валидация `WinnerFleetId` + `WinnerPlayerId` в паре; отдельное событие `BattlePostCommitHookFailedEvent` вместо `BattleCommandRejectedEvent`.
      - `SpaceBattleCompositionRoot.CloseSeasonAndPublishEvents()` возвращает единую пост-lock публикацию `SeasonClosedEvent` в `LeaderboardEventSink` из `TournamentDemoFacade` и `WebCanvasBattleHost` (проверяется в `EndToEndIntegrationTests`); уточнён XML-doc у `HotSwapDefaultRuleConfigs` и подписи `journal rollback` (вместо `2PC`).
    - *Фактически пройденные проверки (`Release`, `0` ошибок, `0` предупреждений):*
      - `dotnet build SpaceBattle.slnx --configuration Release` → `0` ошибок, `0` предупреждений.
      - `scripts\coverage.cmd` → **259/259** (`Architecture`: `28`, `BattleCore`: `132`, `Contracts`: `31`, `Rules`: `45`, `Tournament`: `23`), **100% Line / 100% Branch / 100% Method** по `Contracts`, `BattleCore`, `Rules` и `Tournament`.
  - **Глубокий аудит соответствия курсу (`LEC01`–`LEC07`, `PRAC01`–`PRAC06`) и 4 пакета усиления:**
    - *Пакет 1 (P0):* fault isolation в `BattleWorker` + TTL-очистка `_migrationProxies`, эвакуация при `MoveToWorkerState`, дедупликация в `WorkerScheduler`, глобальный хронологический CCD (`MeteoriteTickPhaseHook` vs `BattleSession`), единый `SpaceBattleCompositionRoot` + маршрутизация всех живых команд через `BattleEndpointGateway` (самодостаточный JSON `ExecutedCommands`), ref-counted `InMemoryActiveBattleChecker` и автозавершение отложенных деактиваций Flow 5.3.
    - *Пакет 2 (P1):* полноценный геймплей Контекстов `3 + 4 + 5`: 3 класса кораблей (`Starfighter`/`Interceptor`/`Cruiser`), 3 оружия (`[1]` Плазма, `[2]` Лазер, `[3]` Торпеда), 4 ИИ-стратегии, формат `1×1`/`2×2` с ИИ-ведомым, серверный Туман войны (`Flow 3.12`), бронебойность (`Flow 3.9`), запрет телепорта/коллизий кораблей в `BattleSession`, station-keeping + резервирование целей + пополнение БК у танкеров, модульное включение плагинов (`Flow 4.7`), интерактивный тест `HS-10` и просмотр `PlayerRatedMatchHistory`.
    - *Пакет 3 (`PRAC01`–`PRAC06`, `LEC05`–`LEC07`):* 4-уровневый IoC с живым `HotSwapProxyRuleScope`, `ScopedBattleCommand`, потокобезопасный `BridgeBattleCommand` (`Volatile` O(1) `Stop`), `TransactionalBattleCommand<T>` (локальный откат журнала `TransactionalStateStore<T>` на сбое шага макрокоманды), runtime-генератор адаптеров `DynamicAdapterGenerator` (`DispatchProxy`) + `StandardIoCStrategies` (`IoC.Register`, `Scopes.New`, `Scopes.Current`, `Scopes.Current.Set`, `Adapter`, `Commands.Macro`), `MacroFleetCompositionBuilder` + `MacroRuleBusBuilder`, поколения шагов `ExpectedTickGeneration` (`N`), двусторонний WebSocket `/ws`, синтетический бенчмарк Endpoint `1W vs 3W` (`EndpointLoadBenchmark`) и живая миграция между двумя процессами ОС (`CrossProcessMigrationRunner`, `PID A != PID B`, 100% Bit-Exact).
    - *Пакет 4 (P2):* усиление `Architecture.Tests` (блокировка `Rules -> Execution`, запрет File/Network I/O и NuGet в домене, запрет `TimeProvider.System`/`TickCount`/`Stopwatch.GetTimestamp`, запрет мутабельных static-коллекций через `FrozenDictionary`, полнота `[JsonDerivedType]` на `IBattleCommand`, автоматический запрет исполняемых `switch` в `src/`), атомарное чтение профиля в `TournamentRatingAndLeaderboardConsumer`, 8-направленные стрелки и диагностика блокировок в `--play`.
- **Тезисы для защиты:**
  - *Как в проекте реализована связь между боем (`BattleCore`), правилами (`Rules`) и турниром (`Tournament`) без нарушения границ?* `SpaceBattle.App` выступает единственным Composition Root: он подключает `RuleBus` к `BattleSession` через DIP-порт `IRuleExecutionPipeline`, а `BattleSessionCompletedEvent` доставляет в `Tournament` через `InMemoryIntegrationEventBus` – при этом `BattleCore` и `Tournament` ничего не знают друг о друге (проверяется `BoundedContextDependencyTests`).
  - *Как UI получает телеметрию плагинов `RuleBus` (топливо, БК, метеориты, заправщики), не нарушая Thread Confinement?* Через `RuleTelemetryObserverPlugin` (`IRulePlugin` с приоритетом `1000`): он исполняется строго на потоке-владельце `BattleWorker` в конце такта (`TickPhase.TickEnd`) и атомарно публикует иммутабельный `RuleTelemetrySnapshot` через `Volatile.Write`, а UI лишь читает эту ссылку без блокировок.
  - *Зачем прятать маршрутизацию `ISessionQueueWriterResolver` и восстановление JSON-снимка за IoC-стратегиями?* Это требование `LEC05` / `PRAC04`: Endpoint и сервер исполнения не привязаны к конкретной реализации таблицы маршрутов или набору плагинов игры – при замене транспорта или состава правил меняется только регистрация в `ScopedRuleContainer` без изменения кода Endpoint и `BattleExecutionServer`.
  - *Где на защите быстро посмотреть соответствие паттернов GoF и принципов SOLID конкретным классам?* В сводной матрице `docs/adr/0005-gof-solid-defense-matrix.md` и архитектурных решениях `docs/adr/0001`–`0004`.

</details>

---

## 5. Правило ведения отчётов

После завершения каждого шага в этот файл вносятся два обновления (в том же или отдельном `docs`-коммите):
1. Статус шага в сводной таблице (раздел 3) и в заголовке шага меняется с `[ ]` на `[x]`.
2. Заполняется раскрывающийся блок **«Отчёт по реализации (для защиты)»** – с точными именами классов, объяснением выбранных паттернов и SOLID-принципов, а также краткими аргументами для ответов на вопросы преподавателя.
