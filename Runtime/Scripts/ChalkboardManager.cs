using UdonSharp;
using UnityEngine;

namespace JanSharp
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    [SingletonScript("422883cc7af78c19e889139a03b3c8bb")] // Runtime/Prefabs/ChalkboardManager.prefab
    public class ChalkboardManager : LockstepGameState
    {
        public override string GameStateInternalName => "jansharp.chalks";
        public override string GameStateDisplayName => "Chalks State";
        public override bool GameStateSupportsImportExport => false;
        public override uint GameStateDataVersion => 0u;
        public override uint GameStateLowestSupportedDataVersion => 0u;
        public override LockstepGameStateOptionsUI ExportUI => null;
        public override LockstepGameStateOptionsUI ImportUI => null;

        [HideInInspector] public Chalkboard[] chalkboards;
        [HideInInspector] public Chalk[] chalks;

        public override void SerializeGameState(bool isExport, LockstepGameStateOptionsData exportOptions)
        {
            foreach (Chalk chalk in chalks)
                chalk.SerializeGameState();
        }

        public override string DeserializeGameState(bool isImport, uint importedDataVersion, LockstepGameStateOptionsData importOptions)
        {
            foreach (Chalk chalk in chalks)
                chalk.DeserializeGameState();
            return null;
        }
    }
}
