// BOT-PERSONA-01 — скрытые серверные характеры ботов.
// Без MonoBehaviour, NetworkBehaviour, Inspector и сетевых сообщений.
using System;
using System.Collections.Generic;

public sealed class ServerBotPersonalityModel
{
    public enum PersonalityKind
    {
        Cautious = 0,       // Осторожный: выше шанс — привлекательнее
        Pragmatic = 1,      // Прагматик: умеренно предпочитает надёжность
        RiskTaker = 2,      // Авантюрист: чаще выбирает риск
        Stubborn = 3,       // Упрямый: тяготеет к одному варианту
        Unpredictable = 4   // Непредсказуемый: почти случайный выбор
    }

    private sealed class Profile
    {
        public PersonalityKind Kind { get; }
        public int FavoriteOption { get; }
        public int PreferredExileTarget { get; }

        public Profile(
            PersonalityKind kind, int favoriteOption, int preferredExileTarget)
        {
            Kind = kind;
            FavoriteOption = favoriteOption;
            PreferredExileTarget = preferredExileTarget;
        }
    }

    private readonly Dictionary<int, Profile> profiles = new();
    private readonly Random random;

    private ServerBotPersonalityModel(int seed)
    {
        random = new Random(seed);
    }

    public int Count => profiles.Count;

    // Вызывается один раз на старте партии, после проверки состава.
    // Каждый тип используется один раз, прежде чем начать второй набор.
    // Идентификатор персонажа остаётся прежним.
    public static bool TryCreate(
        int[] botParticipantIds,
        int seed,
        out ServerBotPersonalityModel model,
        out string error)
    {
        model = null;
        error = "";

        if (botParticipantIds == null ||
            botParticipantIds.Length > LobbyParticipantRegistry.MaximumBots)
        {
            error = $"Допустимо до {LobbyParticipantRegistry.MaximumBots} ботов.";
            return false;
        }

        var unique = new HashSet<int>();
        foreach (int id in botParticipantIds)
        {
            if (id <= 0 || id > LobbyParticipantRegistry.TotalParticipants || !unique.Add(id))
            {
                error = "Неверный или повторяющийся ID бота.";
                return false;
            }
        }

        var created = new ServerBotPersonalityModel(seed);
        var kinds = new[]
        {
            PersonalityKind.Cautious,
            PersonalityKind.Pragmatic,
            PersonalityKind.RiskTaker,
            PersonalityKind.Stubborn,
            PersonalityKind.Unpredictable
        };

        // Fisher–Yates: равномерное перемешивание пяти типов.
        for (int i = kinds.Length - 1; i > 0; i--)
        {
            int j = created.random.Next(i + 1);
            (kinds[i], kinds[j]) = (kinds[j], kinds[i]);
        }

        for (int i = 0; i < botParticipantIds.Length; i++)
        {
            int favoriteOption = created.random.Next(3);
            int botId = botParticipantIds[i];
            // Начальная скрытая антипатия к другому персонажу.
            // Никаких секретных карт или сведений о здоровье.
            int preferredTarget = created.random.Next(1, LobbyParticipantRegistry.TotalParticipants);
            if (preferredTarget >= botId)
                preferredTarget++;

            created.profiles.Add(botId,
                new Profile(kinds[i % kinds.Length], favoriteOption, preferredTarget));
        }

        model = created;
        return true;
    }

    // Используются только публичные, доступные варианты события.
    // originalOption — решение прежней стратегии из bot_voting.json.
    // Профиль лишь задаёт вероятности, никогда не гарантирует выбор.
    public bool TryChooseEventOption(
        int botParticipantId,
        int allowedMask,
        int[] publicChances,
        int originalOption,
        out int chosenOption)
    {
        chosenOption = originalOption;

        if (!profiles.TryGetValue(botParticipantId, out Profile profile) ||
            publicChances == null || publicChances.Length != 3 ||
            (allowedMask & ~7) != 0 || allowedMask == 0 ||
            originalOption < 0 || originalOption >= 3 ||
            (allowedMask & (1 << originalOption)) == 0)
            return false;

        int[] weights = new int[3];
        int total = 0;
        for (int i = 0; i < 3; i++)
        {
            if ((allowedMask & (1 << i)) == 0)
                continue;

            int chance = publicChances[i];
            if (chance < 0 || chance > 95)
                return false;

            int weight;
            switch (profile.Kind)
            {
                case PersonalityKind.Cautious:
                    weight = 15 + 3 * chance;
                    break;
                case PersonalityKind.Pragmatic:
                    weight = 40 + 2 * chance;
                    break;
                case PersonalityKind.RiskTaker:
                    weight = 35 + 2 * (95 - chance);
                    break;
                case PersonalityKind.Stubborn:
                    weight = 40 + (i == profile.FavoriteOption ? 180 : 0);
                    break;
                case PersonalityKind.Unpredictable:
                    weight = 90;
                    break;
                default:
                    return false;
            }

            // Историческая стратегия остаётся мягким предпочтением.
            if (i == originalOption)
                weight += 15;

            weights[i] = weight;
            total += weight;
        }

        if (total <= 0)
            return false;

        int ticket = random.Next(total);
        for (int i = 0; i < 3; i++)
        {
            if (weights[i] == 0)
                continue;

            if (ticket < weights[i])
            {
                chosenOption = i;
                return true;
            }
            ticket -= weights[i];
        }

        return false;
    }

    // Выбор изгнания опирается ТОЛЬКО на список законных кандидатов
    // и количество ИХ ПУБЛИЧНО раскрытых карт. Никаких скрытых
    // характеристик, HP других участников или будущих событий.
    // Порядок раскрытий соответствует порядку candidateIds.
    // Самоголосование допустимо, хотя большинству характеров невыгодно.
    public bool TryChooseExileTarget(
        int botParticipantId,
        int[] candidateIds,
        int[] publicRevealCounts,
        out int chosenTarget)
    {
        chosenTarget = 0;
        if (!profiles.TryGetValue(botParticipantId, out Profile profile) ||
            candidateIds == null || publicRevealCounts == null ||
            candidateIds.Length == 0 ||
            candidateIds.Length != publicRevealCounts.Length ||
            candidateIds.Length > LobbyParticipantRegistry.TotalParticipants)
            return false;

        int[] weights = new int[candidateIds.Length];
        var unique = new HashSet<int>();
        int total = 0;

        for (int i = 0; i < candidateIds.Length; i++)
        {
            int id = candidateIds[i];
            int publicCards = publicRevealCounts[i];
            if (id < 1 || id > LobbyParticipantRegistry.TotalParticipants || !unique.Add(id) ||
                publicCards < 0 || publicCards > 8)
                return false;

            int weight;
            switch (profile.Kind)
            {
                case PersonalityKind.Cautious:
                    // Неизвестный участник кажется менее надёжным.
                    weight = 30 + 25 * (8 - publicCards);
                    break;
                case PersonalityKind.Pragmatic:
                    // Умеренное предпочтение тех, о ком меньше известно.
                    weight = 60 + 14 * (8 - publicCards);
                    break;
                case PersonalityKind.RiskTaker:
                    // Чаще бросает вызов заметным участникам.
                    weight = 30 + 25 * publicCards;
                    break;
                case PersonalityKind.Stubborn:
                    // Сохраняет начальную антипатию между турами/неделями.
                    weight = 45 + (id == profile.PreferredExileTarget ? 250 : 0);
                    break;
                case PersonalityKind.Unpredictable:
                    weight = 100;
                    break;
                default:
                    return false;
            }

            // Голос за себя законен, но у большинства характеров редок.
            if (id == botParticipantId &&
                profile.Kind != PersonalityKind.Unpredictable)
            {
                weight = Math.Max(1, weight / 10);
            }

            weights[i] = weight;
            total += weight;
        }

        if (total <= 0)
            return false;

        int ticket = random.Next(total);
        for (int i = 0; i < weights.Length; i++)
        {
            if (ticket < weights[i])
            {
                chosenTarget = candidateIds[i];
                return true;
            }
            ticket -= weights[i];
        }

        return false;
    }

    // Чистые проверки модели: безопасно запускать из Inspector,
    // без запущенной сети или изменения текущей игровой партии.
    public static bool RunSelfTest(out string error)
    {
        error = "";
        int[] ids = { 1, 2, 3, 4, 5 };
        if (!TryCreate(ids, 123456, out var model, out error))
            return false;

        if (model.Count != 5 ||
            !TryCreate(ids, 123456, out var second, out error))
        {
            error = "Не создан стабильный набор из пяти профилей.";
            return false;
        }

        var assigned = new HashSet<PersonalityKind>();
        foreach (int id in ids)
        {
            if (!model.profiles.TryGetValue(id, out var p) ||
                !second.profiles.TryGetValue(id, out var copy) ||
                p.Kind != copy.Kind ||
                p.FavoriteOption != copy.FavoriteOption ||
                p.PreferredExileTarget != copy.PreferredExileTarget ||
                p.PreferredExileTarget == id ||
                p.PreferredExileTarget < 1 ||
                p.PreferredExileTarget > LobbyParticipantRegistry.TotalParticipants ||
                !assigned.Add(p.Kind))
            {
                error = "Характеры повторяются или нестабильны при том же seed.";
                return false;
            }
        }

        int[] chances = { 95, 0, 40 };
        for (int turn = 0; turn < 100; turn++)
        {
            foreach (int id in ids)
            {
                if (!model.TryChooseEventOption(
                        id, 0b111, chances, 0, out int result) ||
                    result < 0 || result > 2)
                {
                    error = "Неверный выбор при полном наборе вариантов.";
                    return false;
                }

                if (!model.TryChooseEventOption(
                        id, 0b010, chances, 1, out result) ||
                    result != 1)
                {
                    error = "Голосование вышло за разрешённую маску.";
                    return false;
                }
            }
        }

        int[] candidates = { 1, 3, 4, 6 };
        int[] revealed = { 0, 2, 6, 8 };
        for (int iteration = 0; iteration < 300; iteration++)
        {
            foreach (int id in ids)
            {
                if (!model.TryChooseExileTarget(
                        id, candidates, revealed, out int target) ||
                    Array.IndexOf(candidates, target) < 0 ||
                    !model.TryChooseExileTarget(
                        id, new[] { 6 }, new[] { 0 }, out target) ||
                    target != 6)
                {
                    error = "Неверный выбор доступного кандидата на изгнание.";
                    return false;
                }
            }
        }

        if (model.TryChooseExileTarget(6, candidates, revealed, out _) ||
            model.TryChooseExileTarget(1, null, revealed, out _) ||
            model.TryChooseExileTarget(1, candidates, null, out _) ||
            model.TryChooseExileTarget(1, Array.Empty<int>(),
                Array.Empty<int>(), out _) ||
            model.TryChooseExileTarget(1, candidates,
                new[] { 0, 1 }, out _) ||
            model.TryChooseExileTarget(1, new[] { 1, 1 },
                new[] { 0, 1 }, out _) ||
            model.TryChooseExileTarget(1, new[] { 1, 0 },
                new[] { 0, 1 }, out _) ||
            model.TryChooseExileTarget(1, new[] { 1, 7 },
                new[] { 0, 1 }, out _) ||
            model.TryChooseExileTarget(1, new[] { 1, 2 },
                new[] { -1, 1 }, out _) ||
            model.TryChooseExileTarget(1, new[] { 1, 2 },
                new[] { 9, 1 }, out _))
        {
            error = "Недопустимая кандидатура или публичный счётчик.";
            return false;
        }

        if (model.TryChooseEventOption(6, 7, chances, 0, out _) ||
            model.TryChooseEventOption(1, 0, chances, 0, out _) ||
            model.TryChooseEventOption(1, 2, chances, 0, out _) ||
            model.TryChooseEventOption(1, 7, new[] { 96, 0, 40 }, 0, out _) ||
            TryCreate(new[] { 1, 1 }, 1, out _, out _) ||
            TryCreate(new[] { 0, 2 }, 1, out _, out _))
        {
            error = "Недопустимое действие не было отклонено.";
            return false;
        }

        return true;
    }
}
