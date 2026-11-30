using Unity.Jobs;

[assembly: RegisterGenericJobType(typeof(ModBufferSerializationSystem<CattleProduceBuffer, CattleProduceSaved>.SaveJob))]
[assembly: RegisterGenericJobType(typeof(ModBufferDeserializationSystem<CattleProduceBuffer, CattleProduceSaved>.LoadJob))]

// These two systems handle saving and loading our buffer
public partial class CattleProduceSaveSystem : ModBufferSerializationSystem<CattleProduceBuffer, CattleProduceSaved>
{
}

public partial class CattleProduceLoadSystem : ModBufferDeserializationSystem<CattleProduceBuffer, CattleProduceSaved>
{
}
