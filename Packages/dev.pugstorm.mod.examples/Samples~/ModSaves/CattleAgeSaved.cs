// This is the data that gets written to the world save

public struct CattleAgeSaved : IModSavedType
{
    public double age;

    // The TypeHash identifies our saved data in the world save, so every saved struct needs its own random number
    // Never change the TypeHash or the fields in this struct after releasing your mod, otherwise old saves can't be loaded
    public ulong TypeHash => 0x68BD6C558841054CUL;
}
