# ADR-0002: Расширяемость по OCP через `RuleBus`, разрешение конфликтов `HS-6`, `HS-7`, `HS-9`

- **Статус:** Принято
- **Контекст:** По правилам проекта новые игровые механики (расход топлива `4.1–4.2`, боекомплект `4.3`, метеоритный кластер `4.4–4.5`, корабль-заправщик `4.6`) должны добавляться без модификации `SpaceBattle.BattleCore` (OCP). При этом возникают три критических Hot Spot:
  - `HS-6` – необходимость единого детерминированного тактового цикла.
  - `HS-7` – «эффект туннелирования» быстрых ракет и метеоритов между дискретными шагами.
  - `HS-9` – риск неопределённого порядка применения правил и двойного списания ресурсов при нескольких плагинах.

## Решение

1. **Единый 6-фазный детерминированный цикл (`HS-6`):** `BattleSession.StepTick()` исполняет строго упорядоченные этапы (`Phase 1: TickStart & Sensors → Phase 2: Canonical BotInputCollection → Phase 3: ActionExecution → Phase 4: Missile & EnvironmentMovement → Phase 5: CCD CollisionResolution, Batched Damage → Phase 6: Fleet/VictoryEvaluation & TickEnd`) в каноническом порядке `FleetId → ShipId → MissileId` с инъектируемым `IRandomSource` (`SeededRandomSource`) и `TimeProvider`; внешние плагины подключаются в 4 точках `TickPhase` (`TickStart`, `EnvironmentMovement`, `CollisionResolution`, `TickEnd`).
2. **Глобальная непрерывная проверка коллизий CCD (`HS-7`):** `ContinuousCollisionDetector` и `MeteoriteTickPhaseHook` проверяют пересечение траектории отрезков за такт `t ∈ [0, 1]`, упорядочивают попадания ракет и метеоритов по единой хронологии `(t ASC, EntityId ASC)` и применяют урон пакетно, исключая туннелирование быстрой ракеты или метеорита «сквозь» корабль.
3. **Шина `RuleBus` с каноническим приоритетом и модульным выбором плагинов (`HS-9`, `Flow 4.7`):**
   - `BattleCore` определяет узкие порты `IRuleExecutionPipeline`, `IBattleActionInterceptor`, `ITickPhaseHook` и `NoOpRuleExecutionPipeline` (DIP + Null Object).
   - `RuleBus` (Контекст 4) собирается валидирующим `RuleBusBuilder` (и композитным `MacroRuleBusBuilder` без `Build()` в интерфейсе `IRuleBusBuilder`) и упорядочивает плагины строго по `(Priority ASC, RuleId ASC)` с возможностью включать и отключать любой поднабор плагинов (`Fuel`, `Ammo`, `Meteorites`, `Refueler`).
   - Фаза `BeforeAction` реализует *short-circuit*: при первом отказе (`Block`) действие отменяется, а `AfterActionCommitted` не вызывается – исключая двойное списание топлива/боеприпасов.
   - Для локального транзакционного журнала состояния правил предусмотрены `TransactionalStateStore<T>` (in-memory single-store journal с `Begin`/`Commit`/`Rollback`/`Compact`) и декоратор `TransactionalBattleCommand<T>`. **Граница отката:** `TransactionalBattleCommand<T>` откатывает *строго* записи внутри `TransactionalStateStore<T>`, но не побочные эффекты, уже выполненные через `IBattleCommandContext` (позиция, поворот, пуск ракет, доменные события ядра). Текущие плагины `RuleBus` (`Fuel`, `Ammo`, `Meteorites`, `Refueler`) используют `BeforeAction` short-circuit и не подключаются к `TransactionalStateStore<T>`.

## Последствия

- **Плюсы:** подключение или отключение любого набора плагинов (`Fuel`, `Ammo`, `Meteorites`, `Refueler`) не требует ни одной правки в `SpaceBattle.BattleCore`; симуляция на 100% воспроизводима по `seed`.
- **Минусы:** каждый новый плагин обязан явно объявлять `RuleId` и приоритет, чтобы исключить неоднозначность порядка.
