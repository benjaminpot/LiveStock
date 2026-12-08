using System;
using UnityEngine;

namespace LiveStock.Economy
{
    [DisallowMultipleComponent]
    public sealed class MoneyManager : MonoBehaviour
    {
        [SerializeField, Min(0)] private int initialBalance = 0;
        [SerializeField, Min(0)] private int incomePerSecond = 10000;

        private MoneyState state;
        public event Action<string, int> BalanceChanged;
        public bool IncomeSuspended => state.IncomeSuspended;

        private void Awake()
        {
            // server_config.yml overrides the Inspector values; MainGame reloads each round, so edits apply next round.
            state = new MoneyState(
                LiveStock.Config.ServerConfig.Int(LiveStock.Config.ServerConfigKeys.EconomyInitialBalance, initialBalance, 0, 100_000_000),
                LiveStock.Config.ServerConfig.Int(LiveStock.Config.ServerConfigKeys.EconomyIncomePerSecond, incomePerSecond, 0, 100_000_000));
            state.BalanceChanged += OnBalanceChanged;
        }

        public bool RegisterPlayer(string playerId) => state.RegisterPlayer(playerId);
        public bool RemovePlayer(string playerId) => state.RemovePlayer(playerId);
        public bool TryGetBalance(string playerId, out int balance) => state.TryGetBalance(playerId, out balance);
        public bool AddMoney(string playerId, int amount) => state.AddMoney(playerId, amount);
        public bool TrySpendMoney(string playerId, int amount) => state.TrySpendMoney(playerId, amount);
        public bool TrySpendMoney(string playerId, int amount, Action onSpent) =>
            state.TrySpendMoney(playerId, amount, onSpent);
        public void SuspendIncome() => state.SuspendIncome();
        public bool StartIncome(string playerId) => state.StartIncome(playerId);
        public bool StopIncome(string playerId) => state.StopIncome(playerId);
        public void Clear() => state.Clear();

        private void Update() => state.Tick(Time.unscaledDeltaTime);

        private void OnBalanceChanged(string playerId, int balance) => BalanceChanged?.Invoke(playerId, balance);

        private void OnDestroy()
        {
            if (state == null) return;
            state.BalanceChanged -= OnBalanceChanged;
            state.Clear();
        }
    }
}
