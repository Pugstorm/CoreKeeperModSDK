using Unity.Entities;
using UnityEngine;

// This system keeps track of how old every cattle in the world is and saves that age in the world save

// Mod saves only exist on the server, so this system only runs on the server
[WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
public partial class CattleAgeSystem : SystemBase
{
    // How many seconds to wait between each time we log a cattle's age
    private const float TimeBetweenLogs = 10f;

    protected override void OnUpdate()
    {
        // Find all cattle that don't have an age yet and give them one
        var cattleWithoutAgeQuery = SystemAPI.QueryBuilder().WithAll<CattleCD>().WithNone<CattleAgeCD>().Build();
        EntityManager.AddComponent<CattleAgeCD>(cattleWithoutAgeQuery);

        foreach (var (cattleAge, entity) in SystemAPI.Query<RefRW<CattleAgeCD>>().WithEntityAccess())
        {
            var oldAge = cattleAge.ValueRO.age;
            var newAge = oldAge + SystemAPI.Time.DeltaTime;

            cattleAge.ValueRW.age = newAge;

            // Check if the cattle's age has passed another 10 second mark this frame.
            var oldLogCount = (int)(oldAge / TimeBetweenLogs);
            var newLogCount = (int)(newAge / TimeBetweenLogs);

            if (oldLogCount == newLogCount)
            {
                continue;
            }

            Debug.Log($"Cattle {entity} is {newAge} seconds old.");
        }
    }
}
