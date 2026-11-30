// This is the data that gets written to the world save for each item in the produce buffer

public struct CattleProduceSaved : IModSavedType
{
    public ObjectID objectID;
    public int timesProduced;

    // The TypeHash identifies our saved data in the world save, so every saved struct needs its own random number
    // Never change the TypeHash or the fields in this struct after releasing your mod, otherwise old saves can't be loaded
    public ulong TypeHash => 0x4C41E6B1E9DD618DUL;
}
