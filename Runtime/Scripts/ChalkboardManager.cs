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

        private Chalk[] activeChalks = new Chalk[ArrList.MinCapacity];
        private int activeChalksCount = 0;
        private Chalkboard[] activeChalkboards = new Chalkboard[ArrList.MinCapacity];
        private int activeChalkboardsCount = 0;

        [HideInInspector][SerializeField][SingletonReference] private UpdateManager updateManager;
        /// <summary>
        /// <para>Used by <see cref="UpdateManager"/>.</para>
        /// </summary>
        private int customUpdateInternalIndex;

        public void AddActiveChalk(Chalk chalk)
        {
            ArrList.Add(ref activeChalks, ref activeChalksCount, chalk);
            updateManager.Register(this);
        }

        public void RemoveActiveChalk(Chalk chalk)
        {
            ArrList.Remove(ref activeChalks, ref activeChalksCount, chalk);
            if (activeChalksCount == 0)
            {
                ClearActiveBoards();
                updateManager.Deregister(this);
            }
        }

        public void AddActiveChalkboard(Chalkboard chalkboard)
        {
            ArrList.Add(ref activeChalkboards, ref activeChalkboardsCount, chalkboard);
        }

        private void ClearActiveBoards()
        {
            for (int i = 0; i < activeChalkboardsCount; i++)
                activeChalkboards[i].StopShowingPreview();
            ArrList.Clear(ref activeChalkboards, ref activeChalkboardsCount);
        }

        public void CustomUpdate()
        {
            for (int i = 0; i < activeChalksCount; i++)
                activeChalks[i].UpdateActiveChalk();

            for (int i = activeChalkboardsCount - 1; i >= 0; i--)
            {
                Chalkboard chalkboard = activeChalkboards[i];
                if (chalkboard.HasAnyPreviewToDraw)
                    chalkboard.DrawPreview();
                else
                {
                    chalkboard.StopShowingPreview();
                    activeChalkboards[i] = activeChalkboards[--activeChalkboardsCount];
                }
            }
        }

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
