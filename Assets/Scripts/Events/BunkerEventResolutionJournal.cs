// R1-06 r2 — журнал результата события для формата events-3.json
using System;
using System.Collections.Generic;


public enum BunkerEventResultKind
{
    Success,
    Failure,
    NoAction
}


public sealed class BunkerEventResultRecord
{
    public string InstanceKey { get; }
    public string EventId { get; }
    public string OptionId { get; }
    public int ChancePercent { get; }
    public int Roll { get; }
    public BunkerEventResultKind Kind { get; }
    public string Narrative { get; }


    internal BunkerEventResultRecord(
        string instanceKey,
        string eventId,
        string optionId,
        int chancePercent,
        int roll,
        BunkerEventResultKind kind,
        string narrative)
    {
        InstanceKey = instanceKey;
        EventId = eventId;
        OptionId = optionId;
        ChancePercent = chancePercent;
        Roll = roll;
        Kind = kind;
        Narrative = narrative;
    }
}


public sealed class BunkerEventResolutionJournal
{
    private readonly Dictionary<string, BunkerEventResultRecord> records =
        new(StringComparer.Ordinal);


    public int RecordCount => records.Count;


    public bool TryResolveAttempt(
        string instanceKey,
        string eventId,
        string optionId,
        int chancePercent,
        string successText,
        string failureText,
        Func<int> draw,
        out BunkerEventResultRecord record,
        out bool created,
        out string reason)
    {
        record = null;
        created = false;
        reason = "";

        if (string.IsNullOrWhiteSpace(instanceKey) ||
            string.IsNullOrWhiteSpace(eventId) ||
            string.IsNullOrWhiteSpace(optionId) ||
            chancePercent < 0 ||
            chancePercent > 95 ||
            draw == null)
        {
            reason = "Неверные параметры проверки события.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(successText) ||
            string.IsNullOrWhiteSpace(failureText))
        {
            reason = "У варианта нужны success_text и fail_text.";
            return false;
        }


        if (records.TryGetValue(instanceKey, out var previous))
        {
            if (previous.EventId != eventId ||
                previous.OptionId != optionId ||
                previous.ChancePercent != chancePercent ||
                previous.Kind == BunkerEventResultKind.NoAction)
            {
                reason = "Для этого события уже записано другое решение.";
                return false;
            }

            record = previous;
            return true;
        }


        int roll;

        try
        {
            roll = draw();
        }
        catch (Exception exception)
        {
            reason = "Ошибка генерации проверки: " + exception.Message;
            return false;
        }

        if (roll < 1 || roll > 100)
        {
            reason = "Результат проверки должен быть от 1 до 100.";
            return false;
        }


        bool passed = roll <= chancePercent;
        string narrative = passed ? successText : failureText;

        record = new BunkerEventResultRecord(
            instanceKey,
            eventId,
            optionId,
            chancePercent,
            roll,
            passed ? BunkerEventResultKind.Success : BunkerEventResultKind.Failure,
            narrative);

        records.Add(record.InstanceKey, record);
        created = true;
        return true;
    }


    public bool TryResolveNoAction(
        string instanceKey,
        string eventId,
        string narrative,
        out BunkerEventResultRecord record,
        out bool created,
        out string reason)
    {
        record = null;
        created = false;
        reason = "";

        if (string.IsNullOrWhiteSpace(instanceKey) ||
            string.IsNullOrWhiteSpace(eventId))
        {
            reason = "Неверный ключ события.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(narrative))
        {
            reason = "Для бездействия нужен текст исхода.";
            return false;
        }


        if (records.TryGetValue(instanceKey, out var previous))
        {
            if (previous.EventId != eventId ||
                previous.Kind != BunkerEventResultKind.NoAction)
            {
                reason = "Для этого события уже записано другое решение.";
                return false;
            }

            record = previous;
            return true;
        }


        record = new BunkerEventResultRecord(
            instanceKey,
            eventId,
            "no_action",
            0,
            0,
            BunkerEventResultKind.NoAction,
            narrative);

        records.Add(record.InstanceKey, record);
        created = true;
        return true;
    }
}