using Unity.Entities;

// This is the buffer that lives on each cattle while the game is running, each element is one item the cattle has produced and how many times

public struct CattleProduceBuffer : IBufferElementData, IModSerializable<CattleProduceSaved>
{
    public ObjectID objectID;
    public int timesProduced;

    // The version of the saved data. Saved data with a different version will not be loaded
    public int SaveVersion => 1;

    // Called when the world is saved, copies the values we want to save from the buffer element into the saved struct
    public CattleProduceSaved Serialize()
    {
        var saved = new CattleProduceSaved
        {
            objectID = objectID,
            timesProduced = timesProduced
        };

        return saved;
    }

    // Called when the world is loaded, copies the saved values back into the buffer element
    public bool Deserialize(in CattleProduceSaved saved)
    {
        objectID = saved.objectID;
        timesProduced = saved.timesProduced;

        // Returning true tells the game that loading the data succeeded
        return true;
    }
}
