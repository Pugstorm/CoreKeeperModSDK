using Unity.Entities;

// This is the component that lives on each cattle while the game is running

public struct CattleAgeCD : IComponentData, IModSerializable<CattleAgeSaved>
{
    public float age;

    // The version of the saved data. Saved data with a different version will not be loaded
    // Version 1 saved the age as a float in seconds, version 2 saves it as a double in minutes
    // Saves from version 1 are converted to version 2 by CattleAgeMigrationSystem when the world is loaded
    public int SaveVersion => 2;

    // Called when the world is saved, copies the values we want to save from the component into the saved struct
    public CattleAgeSaved Serialize()
    {
        var saved = new CattleAgeSaved
        {
            age = age / 60.0
        };

        return saved;
    }

    // Called when the world is loaded, copies the saved values back into the component
    public bool Deserialize(in CattleAgeSaved saved)
    {
        age = (float)(saved.age * 60.0);

        // Returning true tells the game that loading the data succeeded
        return true;
    }
}
