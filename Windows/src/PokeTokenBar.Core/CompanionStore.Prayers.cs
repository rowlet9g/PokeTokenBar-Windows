namespace PokeTokenBar.Core;

public sealed partial class CompanionStore
{
    public long EggPrayerCount
    {
        get { lock (_stateLock) return _state.EggPrayerCount; }
    }

    // Purely cosmetic: never roll the RNG, add growth, alter a guarantee or
    // replace a prefetched hatch. No Changed event: a click need not rebuild the
    // collection/evolution views or reload every sprite.
    public long? Pray()
    {
        lock (_stateLock)
        {
            if (_state.ActivePokemon is not null) return null;
            if (_state.EggPrayerCount < long.MaxValue) _state.EggPrayerCount++;
            TrySaveState();
            return _state.EggPrayerCount;
        }
    }
}
