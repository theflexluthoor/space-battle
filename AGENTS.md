# AGENTS.md – Space Battle Architectural & Engineering Guidelines

Этот файл задаёт обязательные архитектурные, доменные и инженерные правила проекта **Space Battle** (.NET 10 / C#), выработанные на основе доски `docs/domain/event-storming.pdf`, пошагового плана `docs/implementation-plan.md` и требований курса ООАиП (доц. Е. А. Тюменцев).

## 1. Границы модулей (Bounded Contexts)

Автоматически проверяются фитнес-тестами в `tests/SpaceBattle.Architecture.Tests`:

- `SpaceBattle.Contracts` – не зависит ни от одного доменного проекта и от `SpaceBattle.App`.
- `SpaceBattle.BattleCore` (Контекст 3) – зависит **только** от `SpaceBattle.Contracts` (запрещены `Rules`, `Tournament`, `App`).
- `SpaceBattle.Rules` (Контекст 4) – зависит от `SpaceBattle.Contracts` и разрешённого подмножества `SpaceBattle.BattleCore` (`Abstractions`, `Extensions`, `Primitives`, `Randomness`, `Entities`, `Commands`, `Physics`, `Catalogs`; запрещены `Tournament`, `App`, а также прямая зависимость на `SpaceBattle.BattleCore.Session` и `SpaceBattle.BattleCore.Execution`).
- `SpaceBattle.Tournament` (Контекст 5) – зависит **только** от `SpaceBattle.Contracts` (полная изоляция от `BattleCore`, `Rules`, `App`).
- `SpaceBattle.App` – Composition Root, адаптеры границ `1, 2, 6` и демонстрация (CLI + WebSocket/SSE 60 FPS Defense Console).
- Во всех доменных проектах и `Contracts` запрещены зависимости от `System.Console`, файлового и сетевого I/O (`System.IO.File`/`Directory`, `System.Net.Http`/`Sockets`) и внешних NuGet-пакетов (проверяется `BoundedContextDependencyTests`).

## 2. Принципы SOLID, DDD и правила курса ООАиП

1. **Запрет GoF Singleton и мутабельных `static`-полей/коллекций:**
   - Никаких публичных `static` полей/свойств `Instance`, `Singleton`, `Current`, `Shared` у классов.
   - Никаких мутабельных `static`-полей и мутабельных `static readonly`-коллекций (`Dictionary`, `List`, `HashSet`, `Concurrent*` – для статических таблиц диспетчеризации использовать `FrozenDictionary`). Проверяется `DomainConventionsTests`.
2. **Отказ от ручных `switch` / `if`-лесенок по типам (OCP + полиморфизм):**
   - Полиморфное поведение выражается через интерфейсы и виртуальную диспетчеризацию (`IBattleCommand.Execute`, стратегии, интерцепторы), а не `switch` по типу команды/сущности. Отсутствие исполняемых `switch` в `src/` проверяется автоматически в `DomainConventionsTests`.
3. **Узкие интерфейсы и строгий LSP:**
   - Поведенческие интерфейсы разделены (`IMovable` и `IRotatable` не наследуют друг от друга: ракета движется, но не вращается).
   - Подтип обязан сохранять замкнутость всех операций базового типа.
   - Не использовать паттерн `Composite` для сборки `SpaceShip` из частей.
4. **Паттерн Builder:**
   - В общем интерфейсе строителя (`IFleetCompositionBuilder` и аналогичных) **не** объявляется метод получения результата (`Build()` / `GetResult()`), чтобы не ломать полиморфизм и композицию билдеров.
5. **Дискретная математика и отсутствие накопления погрешности:**
   - Углы курса (`DiscreteAngle`) представляются рациональной дробью `Direction / DirectionsNumber` в кольце вычетов `Z_N` (`N >= 2`).
   - Корабль хранит дискретный угол и скалярный модуль скорости, а вектор скорости вычисляет заново на каждом шаге (ошибка округления `O(1)`, никогда не накапливается).
6. **Конвенции событий и ошибок:**
   - Все классы `IDomainEvent` и `IIntegrationEvent` обязаны быть `sealed`, оканчиваться на суффикс `Event`, быть полностью иммутабельными (без публичных мутабельных сеттеров и полей), валидировать инварианты в конструкторе (`EventId != Guid.Empty`, `OccurredAtUtc != default`, `Enum.IsDefined`) и нормализовать `OccurredAtUtc` в UTC.
   - Ожидаемые бизнес-отказы возвращаются через `DomainResult` / `DomainResult<T>`, а не через исключения.
   - В домене и контрактах запрещены `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.Now`, `DateTimeOffset.UtcNow`, `Random.Shared`, `new Random()` без `seed`, `TimeProvider.System`, `Environment.TickCount`/`TickCount64` и `Stopwatch.GetTimestamp` (проверяется IL-сканером `DomainConventionsTests`) – используются инъекции `TimeProvider` и `IRandomSource`.
7. **JSON-сериализуемость и однопоточность домена:**
   - Value Objects, Strongly Typed ID, конфиги, телеметрия, Read Models, команды (каждая конкретная команда `BattleCore` обязана быть перечислена в `[JsonDerivedType]` на `IBattleCommand`) и события не содержат несериализуемых инфраструктурных ссылок и обязаны поддерживать валидируемый JSON round-trip через `System.Text.Json` (включая `JsonIgnoreCondition.WhenWritingDefault`); внутренние коллекции и `DomainEvents` возвращаются через защитные read-only обёртки (`Array.AsReadOnly`).
   - Агрегаты и внутренние очереди игр остаются однопоточными (Thread Confinement); многопоточность и перенос между потоками инкапсулируются в Deadlock-Free Proxy и воркерах.

## 3. Стандарты сборки, тестов и Git

- **Конфигурация сборки:** `net10.0`, `Nullable=enable`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild=true`, `TreatWarningsAsErrors=true`, `.editorconfig`. Сборка в `Release` обязана проходить с `0` предупреждений.
- **Покрытие кода:** CI требует строго **100% Line Coverage и 100% Branch Coverage** для каждого модуля в конфигурации `Release` (`scripts/coverage.cmd` на Windows, `./scripts/coverage.sh` на Linux/macOS; скрипты сами выполняют проверку гейта 100%).
- **Процесс коммитов (OCP-дисциплина):**
  - 1 шаг плана = 1 атомарный коммит по **Conventional Commits**.
  - Предпочитать добавление новых файлов редактированию существующих.
  - После каждого завершённого шага обновлять статус `[x]` и блок **«Отчёт по реализации (для защиты)»** в `docs/implementation-plan.md`.
