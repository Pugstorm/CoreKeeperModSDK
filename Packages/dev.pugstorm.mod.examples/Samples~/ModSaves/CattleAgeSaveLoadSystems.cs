using Unity.Jobs;

[assembly: RegisterGenericJobType(typeof(ModComponentSerializationSystem<CattleAgeCD, CattleAgeSaved>.SaveJob))]
[assembly: RegisterGenericJobType(typeof(ModComponentDeserializationSystem<CattleAgeCD, CattleAgeSaved>.LoadJob))]

// These two systems handle saving and loading our component
public partial class CattleAgeSaveSystem : ModComponentSerializationSystem<CattleAgeCD, CattleAgeSaved>
{
}

public partial class CattleAgeLoadSystem : ModComponentDeserializationSystem<CattleAgeCD, CattleAgeSaved>
{
}
