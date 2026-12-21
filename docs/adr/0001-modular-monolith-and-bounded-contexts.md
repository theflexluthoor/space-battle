# ADR-0001: Модульный монолит и границы ограниченных контекстов

- **Статус:** Принято
- **Контекст:** По результатам Event Storming (`docs/domain/event-storming.pdf`) система **Space Battle** разделена на три реализуемых ограниченных контекста (`Контекст 3: BattleCore`, `Контекст 4: Rules`, `Контекст 5: Tournament`) и внешние интеграционные границы (`1, 2, 6`). Необходимо гарантировать строгую изоляцию доменов, отсутствие циклических зависимостей и возможность независимого развития или выноса контекста в отдельный сервис.

## Решение

Реализовать систему в виде **Event-Driven Modular Monolith** на `.NET 10` с жёстким графом зависимостей на уровне проектов `.csproj` и автоматическим контролем через архитектурные фитнес-тесты (`SpaceBattle.Architecture.Tests`):

1. `SpaceBattle.Contracts` – не имеет ссылок ни на один доменный проект и на `SpaceBattle.App`; содержит Strongly Typed ID, `DomainResult` / `DomainResult<T>`, маркеры `IDomainEvent` / `IIntegrationEvent` и контракт `BattleSessionCompletedEvent`.
2. `SpaceBattle.BattleCore` (Контекст 3) – зависит **строго** от `SpaceBattle.Contracts`.
3. `SpaceBattle.Rules` (Контекст 4) – зависит от `SpaceBattle.Contracts` и разрешённого подмножества `SpaceBattle.BattleCore` (`Abstractions`, `Extensions`, `Primitives`, `Randomness`, `Entities`, `Commands`, `Physics`, `Catalogs`) с прямым запретом зависимостей от `SpaceBattle.BattleCore.Session` и `SpaceBattle.BattleCore.Execution`.
4. `SpaceBattle.Tournament` (Контекст 5) – зависит **строго** от `SpaceBattle.Contracts` и получает результаты матчей исключительно через `IIntegrationEventConsumer<BattleSessionCompletedEvent>`.
5. `SpaceBattle.App` – единственный **Composition Root**, связывающий контексты через 4-уровневый `ScopedRuleContainer` (`Root → BaseRules → HotSwapProxy → Session`) и `InMemoryIntegrationEventBus`.

## Последствия

- **Плюсы:** нулевая связность между боевой симуляцией и турнирной таблицей; любое нарушение границ или попытка вставить `System.Console`, файловый/сетевой I/O, внешний NuGet-пакет, GoF Singleton, мутабельные `static`-поля/коллекции или исполняемый `switch` мгновенно ломают CI (`BoundedContextDependencyTests`, `DomainConventionsTests`).
- **Минусы:** требуется явное проектирование контрактов обмена (`SpaceBattle.Contracts`) и сборка зависимостей в Composition Root.
