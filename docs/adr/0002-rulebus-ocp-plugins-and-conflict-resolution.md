# ADR-0002: Расширяемость по OCP через `RuleBus`, разрешение конфликтов `HS-6`, `HS-7`, `HS-9`

- **Статус:** Принято
- **Контекст:** По правилам проекта новые игровые механики (расход топлива `4.1–4.2`, боекомплект `4.3`, метеоритный кластер `4.4–4.5`, корабль-заправщик `4.6`) должны добавляться без модификации `SpaceBattle.BattleCore` (OCP). При этом возникают три критических Hot Spot:
  - `HS-6` – необходимость единого детерминированного тактового цикла.
  - `HS-7` – «эффект туннелирования» быстрых ракет и метеоритов между дискретными шагами.
  - `HS-9` – риск неопределённого порядка применения правил и двойного списания ресурсов при нескольких плагинах.

## Решение

1. **Единый 6-фазный детерминированный цикл (`HS-6`):** `BattleSession.StepTick()` исполняет строго упорядоченные фазы (`TickStart → BotInputCollection → ActionExecution → MissileAndEnvironmentMovement → CCDCollisionAndBatchedDamage → VictoryEvaluation → TickEnd`) в каноническом порядке `FleetId → ShipId → MissileId` с инъектируемым `IRandomSource` (`SeededRandomSource`) и `TimeProvider`.
2. **Непрерывная проверка коллизий CCD (`HS-7`):** `ContinuousCollisionDetector` и `MeteoriteTickPhaseHook` проверяют пересечение траектории отрезков за такт `t ∈ [0, 1]` и сортируют события попадания по `(t ASC, EntityId ASC)`, полностью исключая пролёт быстрой ракеты или метеорита «сквозь» корабль.
3. **Шина `RuleBus` с каноническим приоритетом (`HS-9`):**
   - `BattleCore` определяет узкие порты `IRuleExecutionPipeline`, `IBattleActionInterceptor`, `ITickPhaseHook` и `NoOpRuleExecutionPipeline` (DIP + Null Object).
   - `RuleBus` (Контекст 4) собирается валидирующим `RuleBusBuilder` и упорядочивает плагины строго по `(Priority ASC, RuleId ASC)`.
   - Фаза `BeforeAction` реализует *short-circuit*: при первом отказе (`Block`) действие отменяется, а `AfterActionCommitted` не вызывается – исключая двойное списание топлива/боеприпасов.
   - Для транзакционного отката промежуточного состояния плагинов предусмотрен `TransactionalStateStore` (Memento).

## Последствия

- **Плюсы:** подключение или отключение любого набора плагинов (`Fuel`, `Ammo`, `Meteorites`, `Refueler`) не требует ни одной правки в `SpaceBattle.BattleCore`; симуляция на 100% воспроизводима по `seed`.
- **Минусы:** каждый новый плагин обязан явно объявлять `RuleId` и приоритет, чтобы исключить неоднозначность порядка.
