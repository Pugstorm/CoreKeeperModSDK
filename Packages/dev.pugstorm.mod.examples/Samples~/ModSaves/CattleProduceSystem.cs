using Unity.Collections;
using Unity.Entities;
using UnityEngine;

// This system keeps track of what every cattle in the world has produced, like milk from moolins

// This component remembers how much food a cattle had last frame
public struct CattleFoodTrackerCD : IComponentData
{
    public int lastFoodAmount;
}

// Mod saves only exist on the server, so this system only runs on the server
[WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
public partial class CattleProduceSystem : SystemBase
{
    protected override void OnUpdate()
    {
        // Find all cattle that don't have a produce buffer yet and give them an empty one
        var cattleWithoutProduceQuery = SystemAPI.QueryBuilder().WithAll<CattleCD>().WithNone<CattleProduceBuffer>().Build();
        EntityManager.AddComponent<CattleProduceBuffer>(cattleWithoutProduceQuery);

        // Find all cattle that aren't tracking their food yet and start tracking it
        var commandBuffer = new EntityCommandBuffer(Allocator.Temp);

        foreach (var (objectData, entity) in SystemAPI.Query<RefRO<ObjectDataCD>>().WithAll<CattleCD>().WithNone<CattleFoodTrackerCD>().WithEntityAccess())
        {
            commandBuffer.AddComponent(entity, new CattleFoodTrackerCD
            {
                lastFoodAmount = objectData.ValueRO.amount
            });
        }

        commandBuffer.Playback(EntityManager);
        commandBuffer.Dispose();

        foreach (var (objectData, foodTracker, recipes, produce, entity) in SystemAPI.Query<RefRO<ObjectDataCD>, RefRW<CattleFoodTrackerCD>, DynamicBuffer<CanCraftObjectsBuffer>, DynamicBuffer<CattleProduceBuffer>>().WithEntityAccess())
        {
            var oldFoodAmount = foodTracker.ValueRO.lastFoodAmount;
            var newFoodAmount = objectData.ValueRO.amount;

            foodTracker.ValueRW.lastFoodAmount = newFoodAmount;

            // Cattle only use up food when they produce something
            if (newFoodAmount >= oldFoodAmount)
            {
                continue;
            }

            // The item a cattle produces is the first item it can craft, for cows this is milk
            if (recipes.Length == 0)
            {
                continue;
            }

            var producedObjectID = recipes[0].objectID;

            if (producedObjectID == ObjectID.None)
            {
                continue;
            }

            var timesProduced = AddProduce(produce, producedObjectID);

            Debug.Log($"Cattle {entity} has produced {producedObjectID} {timesProduced} times.");
        }
    }

    // Adds one to the produce count of the item, or adds the item to the buffer if it's the first time it was produced
    private static int AddProduce(DynamicBuffer<CattleProduceBuffer> produce, ObjectID producedObjectID)
    {
        for (var i = 0; i < produce.Length; i++)
        {
            var element = produce[i];

            if (element.objectID != producedObjectID)
            {
                continue;
            }

            element.timesProduced++;
            produce[i] = element;

            return element.timesProduced;
        }

        produce.Add(new CattleProduceBuffer
        {
            objectID = producedObjectID,
            timesProduced = 1
        });

        return 1;
    }
}
