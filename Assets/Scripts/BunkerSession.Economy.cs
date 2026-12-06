using System;
using System.IO;
using Bunker.Economy;
using Unity.Netcode;
using UnityEngine;

public partial class BunkerSession
{
    internal struct PublicEconomySnapshot : INetworkSerializeByMemcpy
    {
        public int Food;
        public int Water;
        public int Morale;
        public int FoodCapacity;
        public int WaterCapacity;
        public int MoraleCapacity;
        public int FoodReserves;
        public int WaterReserves;
        public int WeeklyFood;
        public int WeeklyWater;

        public bool Available => FoodCapacity > 0;
    }

    private readonly NetworkVariable<PublicEconomySnapshot> publicEconomy = new(default,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
    private BunkerEconomyConfig economyConfig;
    private BunkerConditionModel economyModel;
    private bool economySnapshotLive;

    internal PublicEconomySnapshot CurrentPublicEconomy => economySnapshotLive ? publicEconomy.Value : default;
    internal string EconomyStartError { get; private set; }
    internal event Action<PublicEconomySnapshot> PublicEconomyChanged;

    private void SpawnEconomy()
    {
        if (IsServer)
            publicEconomy.Value = default;

        EconomyStartError = null;
        economySnapshotLive = true;
        publicEconomy.OnValueChanged += OnPublicEconomyChanged;
        PublicEconomyChanged?.Invoke(CurrentPublicEconomy);
    }

    private void DespawnEconomy()
    {
        publicEconomy.OnValueChanged -= OnPublicEconomyChanged;
        economySnapshotLive = false;
        economyConfig = null;
        economyModel = null;
        ResetWeeklyEconomy();
        EconomyStartError = null;
        PublicEconomyChanged?.Invoke(default);
    }

    private bool TryLoadEconomy(out BunkerEconomyConfig config)
    {
        config = null;
        EconomyStartError = null;
        if (!GetComponent<ServerCardDealer>().TryLoadCardDefinitions(out var definitions))
        {
            EconomyStartError = "Старт отменён. Проверьте каталог карт в Console.";
            return false;
        }

        try
        {
            config = BunkerEconomyConfig.Load(definitions);
            return true;
        }
        catch (InvalidDataException error)
        {
            EconomyStartError = "Старт отменён. Проверьте bunker_economy.json и Console.";
            Debug.LogError(EconomyStartError + "\n" + error.Message, this);
            return false;
        }
    }

    private void StartEconomy(BunkerEconomyConfig config, int survivors)
    {
        economyConfig = config;
        economyModel = new BunkerConditionModel(config);
        ResetWeeklyEconomy();
        PublishEconomy(survivors);
    }

    internal int FoodConsumableAmount(string definitionId) =>
        WeeklyEconomyEnabled && economyConfig.TryGetFoodConsumableAmount(definitionId, out int amount) ? amount : 0;

    internal bool TryApplyFoodConsumable(string definitionId, out string reason)
    {
        if (!IsServer || IsPaused || !WeeklyEconomyEnabled)
        {
            reason = "Расходник сейчас недоступен.";
            return false;
        }
        return economyModel.TryApplyFoodConsumable(definitionId, out reason);
    }

    internal bool FoodShortageForecast()
    {
        var stock = CurrentPublicEconomy;
        int weeks = CurrentWeek < TotalWeeks ? 2 : 1;
        return stock.Food < stock.WeeklyFood * weeks;
    }

    internal void ServerRefreshEconomy()
    {
        if (!IsSpawned || !IsServer || economyModel == null)
            return;

        var inventories = GetComponent<ServerInventoryController>();
        var registry = GetComponent<LobbyParticipantRegistry>();
        if (!inventories.TryGetServerHealthModel(out var health) || !registry.TryGetServerSnapshot(out var records))
            return;

        var exile = GetComponent<ServerExileVoteController>();
        int survivors = 0;
        foreach (var record in records)
        {
            int id = record.ParticipantId;
            if (health.IsAlive(id) && (exile == null || !exile.ServerIsExiled(id)))
                survivors++;
        }

        PublishEconomy(survivors);
    }

    private void PublishEconomy(int survivors)
    {
        var state = economyModel.Current;
        publicEconomy.Value = new PublicEconomySnapshot
        {
            Food = state.Food,
            Water = state.Water,
            Morale = state.Morale,
            FoodCapacity = economyConfig.FoodCapacity,
            WaterCapacity = economyConfig.WaterCapacity,
            MoraleCapacity = economyConfig.MoraleCapacity,
            FoodReserves = state.FoodReserves,
            WaterReserves = state.WaterReserves,
            WeeklyFood = survivors * economyConfig.FoodPerSurvivor,
            WeeklyWater = survivors * economyConfig.WaterPerSurvivor
        };
    }

    private void OnPublicEconomyChanged(PublicEconomySnapshot previous, PublicEconomySnapshot next) =>
        PublicEconomyChanged?.Invoke(next);
}
