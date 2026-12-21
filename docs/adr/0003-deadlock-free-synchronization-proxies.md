# ADR-0003: Deadlock-Free прокси синхронизации и защита инвариантов `HS-8`, `HS-10`, `HS-11`

- **Статус:** Принято
- **Контекст:** В Контекстах 4 и 5 выделены три конкурентных и алгоритмических узких места:
  - `HS-8` – потенциальное «зависание» (логический deadlock) корабля-заправщика при бесконечном преследовании маневрирующего союзника.
  - `HS-10` – встречные параллельные обновления рейтингов двух игроков (AB-BA deadlock), дубли событий и сговор (win-trading).
  - `HS-11` – одновременное массовое завершение боёв, чтение `Top-100` и закрытие сезона с экспортом в аналитику.

## Решение

1. **Защита заправщика от логического зависания (`HS-8`):** `RefuelerUnit` работает на полиморфной 5-состоянной FSM (`Idle → Approaching → Docking → Transferring → Cooldown`) с жёстким бюджетом `MaxApproachTicks`, радиусом стыковки `R_dock`, per-target cooldown, резервированием целей между заправщиками (через `RefuelerAutopilot`), удержанием позиции (`station-keeping`) и пополнением боекомплекта. Заправщик никогда не блокирует манёвры корабля, а при недостижимости цели прерывает подход и переключается на следующего кандидата.
2. **Каноническое упорядочивание блокировок (`HS-10`):**
   - `InMemoryPlayerProfileRepository` остаётся чистым однопоточным хранилищем (SRP).
   - `OrderedLockProfileRepositoryProxy : IPlayerProfileRepository` всегда захватывает блокировки пары игроков в строгом каноническом порядке `min(PlayerId) → max(PlayerId)`, разрывая 4-е условие Коффмана (Circular Wait) и делая AB-BA deadlock математически невозможным.
   - `BattleSessionCompletedHandler` обеспечивает идемпотентность через `IProcessedSessionStore` и `PlayerProfile.HasProcessedSession`, а `SlidingWindowAntiWinTradingPolicy` блокирует накрутку рейтинга.
   - `PlayerDeactivationService` (`5.3`) опрашивает `IActiveBattleChecker` строго *вне* блокировок репозитория.
3. **Lock-Free чтение и плоская запись лидерборда (`HS-11`):**
   - `SeasonLeaderboard` – чистый однопоточный агрегат (SRP) с полиморфными состояниями `Open`/`Closed`.
   - `DeadlockFreeLeaderboardProxy : ISeasonLeaderboard` публикует единый иммутабельный `CachedReadState` (`Top-100`, `AllEntries`, `EntriesByPlayer`, `FinalStandings`) через `Volatile.Write` / `Volatile.Read` (`O(1)` lock-free чтение) и использует ровно один плоский не-вложенный `.NET 10` `Lock` на запись; вызов внешнего порта `IAnalyticsExporter` выполняется строго *после* выхода из `lock`. Прокси **никогда** не вычищает события из `_inner` сам — единственным владельцем `DrainDomainEvents()` остаётся вызывающий сервис (в `SpaceBattle.App` это `TournamentRatingAndLeaderboardConsumer`, который публикует события в `ILeaderboardEventSink` строго *после* снятия `_projectionLock`), что обеспечивает строгий LSP между `SeasonLeaderboard` и `DeadlockFreeLeaderboardProxy`.

## Последствия

- **Плюсы:** отсутствие вложенных блокировок и обратных вызовов под `lock` доказано многопоточными `Barrier`-стресс-тестами и re-entrant тестами без единого зависания; бизнес-агрегаты остаются чистыми и легко тестируемыми.
- **Минусы:** требуется поддержание узких интерфейсов (`IPlayerProfileRepository`, `ISeasonLeaderboard`), строго соблюдающих LSP для прозрачной подмены реального объекта на Proxy.
