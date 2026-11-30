using Unity.Collections;
using Unity.Entities;

// Pets normally get their talents and color when they hatch from an egg or when they are dropped
// Our pet is crafted instead, so this system gives it talents and a color as soon as it lands in a player's inventory

// Talents and colors are rolled by the server, so this system only runs on the server
[WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
public partial class PetAutoInitializeSystem : SystemBase
{
    protected override void OnUpdate()
    {
        var playersWithNewPets = new NativeList<Entity>(Allocator.Temp);

        foreach (var (inventory, player) in SystemAPI.Query<DynamicBuffer<ContainedObjectsBuffer>>().WithAll<PlayerGhost>().WithEntityAccess())
        {
            if (HasPetWithoutTalents(inventory))
            {
                playersWithNewPets.Add(player);
            }
        }

        // PetInitSystem rolls the talents and color for every pet in the inventory we point it to
        foreach (var player in playersWithNewPets)
        {
            var initializeEntity = EntityManager.CreateEntity();

            EntityManager.AddComponentData(initializeEntity, new PetInitializeAuxDataCD { EntityContainingPet = player });

            // Makes sure this temporary entity is never written to the world save
            EntityManager.AddComponent<BlockSaveCD>(initializeEntity);
        }

        playersWithNewPets.Dispose();
    }

    private static bool HasPetWithoutTalents(DynamicBuffer<ContainedObjectsBuffer> inventory)
    {
        foreach (var containedObject in inventory)
        {
            // Pets that already have talents and a color have aux data
            if (containedObject.objectID == ObjectID.None || containedObject.auxDataIndex != 0)
            {
                continue;
            }

            var objectInfo = PugDatabase.GetObjectInfo(containedObject.objectID, containedObject.variation);

            if (objectInfo != null && objectInfo.objectType == ObjectType.Pet)
            {
                return true;
            }
        }

        return false;
    }
}
