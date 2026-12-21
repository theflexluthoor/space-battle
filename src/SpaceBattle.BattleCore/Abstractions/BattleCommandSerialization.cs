using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json.Serialization;

using SpaceBattle.BattleCore.Commands;
using SpaceBattle.Contracts.Results;

namespace SpaceBattle.BattleCore.Abstractions;

/// <summary>
/// Validates whether an <see cref="IBattleCommand"/> instance belongs to the closed polymorphic JSON contract
/// declared via <see cref="JsonDerivedTypeAttribute"/> on <see cref="IBattleCommand"/>.
/// Preserves OCP: registering a new derived type on <see cref="IBattleCommand"/> automatically extends this validator.
/// </summary>
public static class BattleCommandSerialization
{
    private static readonly FrozenSet<Type> SerializableTypes = typeof(IBattleCommand)
        .GetCustomAttributes<JsonDerivedTypeAttribute>(inherit: false)
        .Select(static attribute => attribute.DerivedType)
        .ToFrozenSet();

    public static DomainResult ValidateSerializable(IBattleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);

        Type commandType = command.GetType();
        if (!SerializableTypes.Contains(commandType))
        {
            return DomainResult.Failure(
                "Command.NonSerializableType",
                $"Command type '{commandType.FullName}' is not registered for JSON serialization on IBattleCommand.");
        }

        if (command is MacroBattleCommand macro)
        {
            IReadOnlyList<IBattleCommand> children = macro.Commands;
            for (int index = 0; index < children.Count; index++)
            {
                DomainResult childResult = ValidateSerializable(children[index]);
                if (childResult.IsFailure)
                {
                    return childResult;
                }
            }
        }

        return DomainResult.Success();
    }
}
