// HEALTH-01 r1
using System;
using System.Collections.Generic;

public sealed class BunkerHealthModel
{
    public const int MaxHp = 10;
    public const int HealingAmount = 2;

    private readonly Dictionary<int, int> health = new();
    private bool initializationComplete;

    public bool IsInitialized => initializationComplete;
    public int ParticipantCount => health.Count;

    public void AddStartingHealth(int participantId, int initialHp)
    {
        if (initializationComplete)
            throw new InvalidOperationException(
                "Инициализация здоровья уже завершена.");

        if (participantId <= 0)
            throw new ArgumentOutOfRangeException(nameof(participantId));

        if (initialHp < 1 || initialHp > MaxHp)
            throw new ArgumentOutOfRangeException(
                nameof(initialHp),
                "Начальное HP должно быть от 1 до 10.");

        if (health.ContainsKey(participantId))
            throw new InvalidOperationException(
                "Здоровье персонажа уже зарегистрировано.");

        health.Add(participantId, initialHp);
    }

    public void CompleteInitialization()
    {
        if (initializationComplete || health.Count == 0)
            throw new InvalidOperationException(
                "Некорректное завершение инициализации здоровья.");

        initializationComplete = true;
    }

    public bool TryGetHealth(int participantId, out int currentHp)
    {
        return health.TryGetValue(participantId, out currentHp);
    }

    public bool IsAlive(int participantId)
    {
        return initializationComplete &&
               health.TryGetValue(participantId, out int currentHp) &&
               currentHp > 0;
    }

    public bool TryApplyDamage(
        int participantId,
        int damage,
        out bool died,
        out string reason)
    {
        died = false;

        if (!initializationComplete)
            return Fail("Здоровье ещё не подготовлено.", out reason);

        if (damage <= 0)
            return Fail("Урон должен быть положительным.", out reason);

        if (!health.TryGetValue(participantId, out int currentHp))
            return Fail("Неизвестный персонаж.", out reason);

        if (currentHp == 0)
            return Fail("Персонаж уже погиб.", out reason);

        int remainingHp = Math.Max(0, currentHp - damage);

        health[participantId] = remainingHp;
        died = remainingHp == 0;

        reason = "";
        return true;
    }

    public bool TryHealTwoHp(
        int participantId,
        out int restoredHp,
        out string reason)
    {
        restoredHp = 0;

        if (!initializationComplete)
            return Fail("Здоровье ещё не подготовлено.", out reason);

        if (!health.TryGetValue(participantId, out int currentHp))
            return Fail("Неизвестный персонаж.", out reason);

        if (currentHp == 0)
            return Fail(
                "Персонаж погиб. Лечение не воскрешает.",
                out reason);

        if (currentHp >= MaxHp)
            return Fail("HP уже полностью восстановлено.", out reason);

        int newHp = Math.Min(MaxHp, currentHp + HealingAmount);

        restoredHp = newHp - currentHp;
        health[participantId] = newHp;

        reason = "";
        return true;
    }

    private static bool Fail(string message, out string reason)
    {
        reason = message;
        return false;
    }
}