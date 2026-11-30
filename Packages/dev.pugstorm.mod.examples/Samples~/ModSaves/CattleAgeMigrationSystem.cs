using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

// Version 1 of this example saved each cattle's age as a float in seconds, version 2 saves it as a double in minutes
// Worlds saved with version 1 still contain the old data, so this system converts it when the world is loaded.
// Without a migration, saved data with an old version would break since the code and saved data wouldn't match

// This is what CattleAgeSaved looked like in version 1, so we can still read the old data
public struct CattleAgeSavedV1
{
    public float age;
}

// Systems in ConvertInSerializeWorldSystemGroup run once every time a world is loaded, before the saved mod data is loaded into the game
[UpdateInGroup(typeof(ConvertInSerializeWorldSystemGroup))]
public partial class CattleAgeMigrationSystem : SystemBase
{
    protected override void OnUpdate()
    {
        var typeHash = default(CattleAgeSaved).TypeHash;
        var oldSize = UnsafeUtility.SizeOf<CattleAgeSavedV1>();

        // Find every saved entity with mod data, including disabled entities and entities in parts of the world that aren't loaded
        using var query = EntityManager.CreateEntityQuery(new EntityQueryDesc
        {
            All = new[] { ComponentType.ReadWrite<ModRecordSerializedBuffer>(), ComponentType.ReadWrite<ModDataSerializedBuffer>() },
            Options = EntityQueryOptions.IncludeDisabledEntities,
        });

        using var entities = query.ToEntityArray(Allocator.Temp);

        foreach (var entity in entities)
        {
            // Each entity stores a list of records, and the saved bytes of every record in one data buffer
            var records = EntityManager.GetBuffer<ModRecordSerializedBuffer>(entity);
            var data = EntityManager.GetBuffer<ModDataSerializedBuffer>(entity);

            for (int i = 0; i < records.Length; i++)
            {
                var record = records[i];

                // Only convert our own data that was saved with version 1
                if (record.TypeHash != typeHash || record.Version != 1)
                {
                    continue;
                }

                // Skip broken records instead of reading outside of them
                if (!record.IsValid(data.Length) || record.Length != oldSize)
                {
                    continue;
                }

                var oldSaved = ModSavedRecords.Read<CattleAgeSavedV1>(data, record);

                // The new data is bigger than the old data, so it doesn't fit in the old record
                // For this reason we remove the old record and add a new version 2 record with room for the new data
                ModSavedRecords.RemoveRecord(records, data, i);
                var newRecord = ModSavedRecords.AppendRecord<CattleAgeSaved>(records, data, typeHash, 2, 1);
                ModSavedRecords.Write(data, newRecord, new CattleAgeSaved { age = oldSaved.age / 60.0 });

                // Removing the record moved the next record into this index, so check this index again
                // The new record was added at the end with version 2, so it will be skipped
                i--;
            }
        }
    }
}
