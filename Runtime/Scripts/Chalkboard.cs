using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

namespace JanSharp
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class Chalkboard : LockstepGameState
    {
        [Tooltip("Best to capitalize each word and include the word 'Chalkboard'")]
        public string uniqueDisplayName = "Unnamed Chalkboard";
        public override string GameStateInternalName => $"jansharp.chalkboard-{uniqueDisplayName.ToLower().Replace(' ', '-')}";
        public override string GameStateDisplayName => uniqueDisplayName;
        public override bool GameStateSupportsImportExport => false;
        public override uint GameStateDataVersion => 0u;
        public override uint GameStateLowestSupportedDataVersion => 0u;
        public override LockstepGameStateOptionsUI ExportUI => null;
        public override LockstepGameStateOptionsUI ImportUI => null;

        public Transform bottomLeft;
        public Transform topRight;
        public Renderer targetRenderer;
        public Renderer dummyRenderer;
        public Slider progressBar;
        public string texturePropertyName = "_MainTex";
        public Material blitMaterial;

        private int showPointerPropId;
        private int pointerLocationAndRadiusPropId;
        private int pointerColorPropId;
        private int texturePropId;
        private int colorPropId;
        private int radiusPropId;
        private int fromToPropId;
        private int controlPointsPropId;
        private int fromToArrayPropId;

        private Texture blankTexture;
        private RenderTexture tempTexture;
        private RenderTexture activeTexture;
        private MaterialPropertyBlock mpb;
        private Vector4[] fromToBatch = new Vector4[32];
        [System.NonSerialized] public float xAspectRatio;
        [System.NonSerialized] public float yAspectRatio;
        [System.NonSerialized] public float resolution;

        [HideInInspector] public uint boardId;
        [HideInInspector] public Transform boardParent;
        [HideInInspector][SingletonReference] public ChalkboardManager chalkboardManager;
        private int localUsageCount;
        private const int AttemptToTakeOwnershipInterval = 250;
        private ulong[] allActions = new ulong[64];
        private int allActionsCount;
        private ulong currentActions;
        private int currentActionsIndex;
        private const int ActionBitCount = 21;
        private const int AxisBitCount = 10;
        private const ulong MetadataFlag = 0x8000000000000000UL;
        private const ulong ActionCountMetadataFlag = 0x4000000000000000UL;
        private const ulong PointHasPrev = 0x100000UL;
        private const ulong ActionBits = 0x1fffffUL;
        private const int IntPointHasPrev = 0x100000;
        private const int IntUnusedAction = 0; // x + y
        /// <summary>
        /// <para>With y 0 it is a special action. x also being 0 means it is unused. Non zero x means it is a
        /// switch to a chalk with an index of <c>x - 1</c>.</para>
        /// </summary>
        private const int IntSpecialY = 0; // just y
        private const int IntAxisBits = 0x3ff;
        /// <summary>
        /// <para>Dividing by this value to convert synced values into 0-1 range is never actually going to
        /// reach 1. However since y 0 is special, well, y 0 is also never going to get reached. So it is
        /// almost consistent, it is just x which could be 0.</para>
        /// <para>The benefit to dividing by 1024 rather than 1023 is that steps will actually be aligned with
        /// pixels if we assume the texture to be powers of two, which is likely.</para>
        /// <para>Also note that with the <see cref="pixelCenterShift"/>, using 1023 could exceed 1.</para>
        /// </summary>
        public const float FloatSyncedResolution = 1 << 16;
        public const float FloatHighestSyncedAxisValue = FloatSyncedResolution - 1f;
        private Vector2 pixelCenterShift = new Vector2(0.5f, 0.5f);
        private Chalk prevChalk;
        private Vector2Int prevPoint;
        private bool waitingToStartSending;
        private bool firstSend;
        private bool sending;
        private ulong syncedActions1;
        private ulong syncedActions2;
        private ulong syncedActions3;
        private ulong syncedActions4;
        private float expectedReceivedActionsCount = float.PositiveInfinity;
        private float currentReceivedActionIndex;
        private int currentSyncedIndex;
        private int actionsCountRequiredToSync;
        private bool catchingUp;
        private bool catchingUpWithTheQueue;
        private Chalk receivedChalk;
        private Vector2Int receivedPrevPoint;
        private const float SyncFrequency = 0.3f;
        private const float LateJoinerSyncDelay = 15f;
        private int requestSerializationDelayedCount;
        private ulong[] catchUpQueue;
        private int catchUpQueueCount;
        private int catchUpQueueIndex;
        private bool somebodyIsCatchingUp;
        private bool ignoreNextSync = true;

#if UNITY_EDITOR && !COMPILER_UDONSHARP
        private void Reset()
        {
            // Runtime/Materials/ChalkboardBlit.mat
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath("820cf1b2fb12ef97d87a2ce6b7288e63");
            blitMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(path);
        }
#endif

        private void Start()
        {
            showPointerPropId = VRCShader.PropertyToID("_ShowPointer");
            pointerLocationAndRadiusPropId = VRCShader.PropertyToID("_PointerLocationAndRadius");
            pointerColorPropId = VRCShader.PropertyToID("_PointerColor");
            texturePropId = VRCShader.PropertyToID(texturePropertyName);
            colorPropId = VRCShader.PropertyToID("_Color");
            radiusPropId = VRCShader.PropertyToID("_Radius");
            fromToPropId = VRCShader.PropertyToID("_FromTo");
            controlPointsPropId = VRCShader.PropertyToID("_ControlPoints");
            fromToArrayPropId = VRCShader.PropertyToID("_FromToArray");

            blankTexture = targetRenderer.sharedMaterial.GetTexture(texturePropId);
            int width = blankTexture.width;
            int height = blankTexture.height;
            xAspectRatio = Mathf.Min(1f, width / (float)height) / FloatSyncedResolution;
            yAspectRatio = Mathf.Min(1f, height / (float)width) / FloatSyncedResolution;
            resolution = System.Math.Max(width, height);
            // https://creators.vrchat.com/worlds/udon/vrc-graphics/
            // Meta Quest Exceptions
            // VRCGraphics.Blit will not work on the Quest GPU unless you:
            // Add ZTest Always to the shader OR Turn off the depth on the target RenderTexture.
            // Failing to do so will cause the operation to fail.
            //
            // I am going to assume that depth 0 means turning off depth,
            // but the shader also has ZTest Always so it doesn't really matter.
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            tempTexture = new RenderTexture(width, height, depth: 0);
            sw.Stop();
            Debug.Log($"<dlt> creating render texture: width: {width}, height: {height}, ms: {sw.Elapsed.TotalMilliseconds:f3}");
            sw.Restart();
            activeTexture = new RenderTexture(width, height, depth: 0);
            sw.Stop();
            Debug.Log($"<dlt> creating render texture: width: {width}, height: {height}, ms: {sw.Elapsed.TotalMilliseconds:f3}");

            dummyRenderer.sharedMaterial = blitMaterial;
            blitMaterial = dummyRenderer.material; // Create a new instance of the material.
            Destroy(dummyRenderer.gameObject);
            blitMaterial.SetTexture("_BlankTex", blankTexture);

            mpb = new MaterialPropertyBlock();
            mpb.SetTexture(texturePropId, activeTexture);
            targetRenderer.SetPropertyBlock(mpb);

            ClearBlit();
        }

        public void HidePointer()
        {
            mpb.SetInteger(showPointerPropId, 0);
            targetRenderer.SetPropertyBlock(mpb);
        }

        public void ShowPointer(Chalk chalk, Vector2Int point)
        {
            mpb.SetInteger(showPointerPropId, 1);
            Vector4 locationAndRadius = (Vector4)GetPointForBlit(point);
            locationAndRadius.z = chalk.radius;
            mpb.SetVector(pointerLocationAndRadiusPropId, locationAndRadius);
            mpb.SetColor(pointerColorPropId, chalk.color);
            targetRenderer.SetPropertyBlock(mpb);
        }

        private void ClearBlit()
        {
            VRCGraphics.Blit(blankTexture, activeTexture, blitMaterial, pass: 0);
        }

        private void DrawPointBlit(Vector2 point)
        {
            blitMaterial.SetVector(fromToPropId, point);
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 1);
            SwapRenderTextures();
        }

        private void ErasePointBlit(Vector2 point)
        {
            blitMaterial.SetVector(fromToPropId, point);
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 2);
            SwapRenderTextures();
        }

        private void DrawLineBlit(Vector2 from, Vector2 to)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 3);
            SwapRenderTextures();
        }

        private void EraseLineBlit(Vector2 from, Vector2 to)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 4);
            SwapRenderTextures();
        }

        private void DrawLinesBlit() // TODO: Use this when drawing many lines.
        {
            blitMaterial.SetVectorArray(fromToArrayPropId, fromToBatch);
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 5);
            SwapRenderTextures();
        }

        private void EraseLinesBlit() // TODO: Use this when drawing many lines.
        {
            blitMaterial.SetVectorArray(fromToArrayPropId, fromToBatch);
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 6);
            SwapRenderTextures();
        }

        private void DrawCurveBlit(Vector2 prev, Vector2 from, Vector2 to, Vector2 next)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            blitMaterial.SetVector(controlPointsPropId, new Vector4(prev.x, prev.y, next.x, next.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 7);
            SwapRenderTextures();
        }

        private void EraseCurveBlit(Vector2 prev, Vector2 from, Vector2 to, Vector2 next)
        {
            blitMaterial.SetVector(fromToPropId, new Vector4(from.x, from.y, to.x, to.y));
            blitMaterial.SetVector(controlPointsPropId, new Vector4(prev.x, prev.y, next.x, next.y));
            VRCGraphics.Blit(activeTexture, tempTexture, blitMaterial, pass: 8);
            SwapRenderTextures();
        }

        private void SwapRenderTextures()
        {
            RenderTexture swap = tempTexture;
            tempTexture = activeTexture;
            activeTexture = swap;
            mpb.SetTexture(texturePropId, activeTexture);
            targetRenderer.SetPropertyBlock(mpb);
        }

        private Vector2 GetPointForBlit(Vector2Int point)
        {
            return ((Vector2)point + pixelCenterShift) / FloatSyncedResolution;
        }

        public void Clear()
        {
            SendCustomNetworkEvent(NetworkEventTarget.All, nameof(ClearInternal));
        }

        public void ClearInternal()
        {
            ClearBlit();
            allActions = new ulong[64]; // to free up that memory
            allActionsCount = 0;
            currentActions = 0;
            currentActionsIndex = 0;
            prevChalk = null;
            prevPoint = Vector2Int.zero;
            waitingToStartSending = false;
            sending = false;
            firstSend = false;
            catchingUp = false;
            catchingUpWithTheQueue = false;
            if (progressBar != null)
                progressBar.gameObject.SetActive(false);
            somebodyIsCatchingUp = false;
            receivedChalk = null; // just to clear the reference, really. syncing doesn't happen anymore
            catchUpQueue = null;
            catchUpQueueCount = 0; // reset to stop CatchUpWithQueue if it's running
            catchUpQueueIndex = 0; // reset to stop CatchUpWithQueue if it's running
        }

        public void DrawPoint(Chalk chalk, Vector2Int point)
        {
            IncrementLocalUse();
            UseChalk(chalk);
            AddAction(point.x | (point.y << AxisBitCount));
            // if (!catchingUp && !catchingUpWithTheQueue)
            DrawPointInternal(chalk, point);
            prevPoint = point;
        }

        public void DrawLine(Chalk chalk, Vector2Int from, Vector2Int to)
        {
            IncrementLocalUse();
            UseChalk(chalk);
            if (from != prevPoint)
                AddAction(from.x | (from.y << AxisBitCount));
            AddAction(to.x | (to.y << AxisBitCount) | IntPointHasPrev);
            // if (!catchingUp && !catchingUpWithTheQueue)
            DrawLineInternal(chalk, from, to);
            prevPoint = to;
        }

        public void DrawCurve(Chalk chalk, Vector2Int prev, Vector2Int from, Vector2Int to, Vector2Int next)
        {
            IncrementLocalUse();
            UseChalk(chalk);
            // if (!catchingUp && !catchingUpWithTheQueue)
            DrawCurveInternal(chalk, prev, from, to, next);
            // TODO: Save actions.
        }

        private void IncrementLocalUse()
        {
            // // if some player is drawing on a board a lot then we'll try making them the owner of it.
            // // that's purely done to spread out ownerships and with it load between players
            // if (((++localUsageCount) % AttemptToTakeOwnershipInterval) == 0)
            //     Networking.SetOwner(Networking.LocalPlayer, this.gameObject);
        }

        private void UseChalk(Chalk chalk)
        {
            if (chalk == prevChalk)
                return;
            prevChalk = chalk;
            // The right side of the | is redundant, but kept for find all references of IntSpecialY sake.
            AddAction(((int)chalk.chalkId + 1) | (IntSpecialY << AxisBitCount));
            prevPoint = Vector2Int.zero;
        }

        private void AddAction(int action)
        {
            currentActions |= ((ulong)action) << (currentActionsIndex * ActionBitCount);
            if (++currentActionsIndex == 3)
            {
                AddToAllActions(currentActions);
                currentActions = 0;
                currentActionsIndex = 0;
            }
        }

        private void AddToAllActions(ulong actions)
        {
            if (catchingUp || catchingUpWithTheQueue)
            {
                if (catchUpQueueCount == catchUpQueue.Length)
                {
                    ulong[] newCatchUpQueue = new ulong[catchUpQueueCount * 2];
                    catchUpQueue.CopyTo(newCatchUpQueue, 0);
                    catchUpQueue = newCatchUpQueue;
                }
                catchUpQueue[catchUpQueueCount++] = actions;
            }
            else
            {
                AddToAllActionsInternal(actions);
            }
        }

        private void AddToAllActionsInternal(ulong actions)
        {
            if (allActionsCount == allActions.Length)
            {
                ulong[] newAllActions = new ulong[allActionsCount * 2];
                allActions.CopyTo(newAllActions, 0);
                allActions = newAllActions;
            }
            allActions[allActionsCount++] = actions;
        }

        private void DrawPointInternal(Chalk chalk, Vector2Int point)
        {
            blitMaterial.SetColor(colorPropId, chalk.color);
            blitMaterial.SetFloat(radiusPropId, chalk.radius);
            if (chalk.isEraser)
                ErasePointBlit(GetPointForBlit(point));
            else
                DrawPointBlit(GetPointForBlit(point));
        }

        private void DrawLineInternal(Chalk chalk, Vector2Int from, Vector2Int to)
        {
            blitMaterial.SetColor(colorPropId, chalk.color);
            blitMaterial.SetFloat(radiusPropId, chalk.radius);
            if (chalk.isEraser)
                EraseLineBlit(GetPointForBlit(from), GetPointForBlit(to));
            else
                DrawLineBlit(GetPointForBlit(from), GetPointForBlit(to));
        }

        private void DrawCurveInternal(Chalk chalk, Vector2Int prev, Vector2Int from, Vector2Int to, Vector2Int next)
        {
            blitMaterial.SetColor(colorPropId, chalk.color);
            blitMaterial.SetFloat(radiusPropId, chalk.radius);
            if (chalk.isEraser)
                EraseCurveBlit(GetPointForBlit(prev), GetPointForBlit(from), GetPointForBlit(to), GetPointForBlit(next));
            else
                DrawCurveBlit(GetPointForBlit(prev), GetPointForBlit(from), GetPointForBlit(to), GetPointForBlit(next));
        }

        public override void OnPlayerJoined(VRCPlayerApi player)
        {
            if (player.isMaster) // first player joining, we have to ignore it because they can't send to themselves so they would get stuck
                return;
            if (Networking.IsOwner(this.gameObject))
                InitSending();
            else if (player.isLocal) // technically this doesn't have to be an else if (I don't think) but it makes no sense to ever do both
            {
                catchingUp = true;
                if (progressBar != null)
                    progressBar.gameObject.SetActive(true);
                catchUpQueue = new ulong[8];
            }
        }

        // public override void OnOwnershipTransferred(VRCPlayerApi player)
        // {
        //     if (catchingUp && player.isLocal)
        //     {
        //         // well, the person sending to us left and assuming what is stated below about instance masters and ownership
        //         // is correct we are now the one with the most information about the board, even though we don't have all of it.
        //         // so we just pretend that we finished catching up
        //         Debug.Log($"<dlt> we're not caught up but the last person having all data about the board left, so we're moving on.");
        //         StartCatchingUpWithQueue();

        //         // if someone else is also still catching up we have to tell them that there is nothing to receive anymore.
        //         // we can't use the `somebodyIsCatchingUp` flag because if we ourselves were catching up we then that flag
        //         // is always false. Changing that without also making it true when only we are catching up is not straight
        //         // forward so we just sync the "we're done" metadata flag no matter what
        //         sending = true;
        //         // technically these 2 should already (still) be 0 at this point, but there is no need to save on these 2 statements
        //         currentSyncedIndex = 0;
        //         actionsCountRequiredToSync = 0;
        //         RequestSerialization();
        //         return;
        //     }
        //     // I remember hearing something about "the master of the instance is always the one who's been the longest in the instance"
        //     // and I've also heard that "the default owner of any object is the master", which would make me guess that if the current
        //     // owner of this object leaves (or crashes, same thing) the player who's been in the instance the longest becomes the owner.
        //     // If that is true then that works in our favor because the player who's been in the instance the longest naturally has
        //     // the most information about all the boards in the world.
        //     // Even if this isn't the case, trying to figure out who still has the most information about a board and transferring
        //     // ownership to them is damn near impossible. Like it's not impossible but not reasonable or feasible
        //     //
        //     // also note that if the player who was sending for late joiners leaves/crashes then the new owner is just going to start
        //     // from the beginning. I thought about syncing the index for about where we're at, but it actually adds quite a lot of
        //     // complexity. So considering this isn't exactly common I'll call it good enough since it doesn't break at least... in theory
        //     if (somebodyIsCatchingUp && player.isLocal)
        //     {
        //         catchingUp = false;
        //         catchingUpWithTheQueue = false;
        //         if (progressBar != null)
        //             progressBar.gameObject.SetActive(false);
        //         catchUpQueue = null;
        //         catchUpQueueCount = 0;
        //         catchUpQueueIndex = 0;
        //         receivedChalk = null;
        //         InitSending();
        //     }
        // }

        // public override bool OnOwnershipRequest(VRCPlayerApi requestingPlayer, VRCPlayerApi requestedOwner)
        // {
        //     return !somebodyIsCatchingUp && !catchingUp && !catchingUpWithTheQueue && !sending && !waitingToStartSending;
        // }

        private void InitSending()
        {
            SendCustomEventDelayedSeconds(nameof(RequestSerializationDelayed), LateJoinerSyncDelay); // honestly... I'm annoyed
            requestSerializationDelayedCount++;
            somebodyIsCatchingUp = false;
            sending = false;
            waitingToStartSending = true;
        }

        public override void OnPreSerialization()
        {
            if (ignoreNextSync)
                return;
            syncedActions1 = GetNextActions();
            syncedActions2 = GetNextActions();
            syncedActions3 = GetNextActions();
            syncedActions4 = GetNextActions();
            if (sending)
                SendCustomEventDelayedSeconds(nameof(RequestSerializationLoop), SyncFrequency);
        }

        private ulong GetNextActions()
        {
            if (!sending)
            {
#if ChalkboardDebug
                Debug.Log($"<dlt> Currently not sending or done with sending, sending no-op '0'.");
#endif
                return 0UL;
            }
            if (firstSend)
            {
                // for some reason `|` doesn't understand the difference between implicit and explicit casts
                // so it's still complaining even with an explicit cast. Just using `+` instead because
                // none of the bits will be used twice anyway so it does the same thing
#if ChalkboardDebug
                Debug.Log($"<dlt> informing everyone that we're about to sync {actionsCountRequiredToSync} actions");
#endif
                firstSend = false;
                return MetadataFlag | ActionCountMetadataFlag + (ulong)actionsCountRequiredToSync;
            }
#if ChalkboardDebug
            Debug.Log($"<dlt> sending {currentSyncedIndex + 1}/{actionsCountRequiredToSync + 1}");
#endif
            if (currentSyncedIndex >= actionsCountRequiredToSync)
            {
                sending = false;
                return MetadataFlag;
            }
            return allActions[currentSyncedIndex++];
        }

        public void RequestSerializationDelayed()
        {
            if ((--requestSerializationDelayedCount) == 0)
                RequestSerializationLoop();
        }

        public void RequestSerializationLoop()
        {
            if (waitingToStartSending)
            {
                // it is at this point that the joined player can actually receive the packets we are sending
                // so initialize how far we need to sync here instead of in on player joined
                AddToAllActions(currentActions);
                currentActions = 0;
                currentActionsIndex = 0;
                actionsCountRequiredToSync = allActionsCount;
                currentSyncedIndex = 0;
                waitingToStartSending = false;
                firstSend = true;
                sending = true;
            }
            // RequestSerialization();
        }

        public override void OnPostSerialization(SerializationResult result)
        {
#if ChalkboardDebug
            Debug.Log($"<dlt> on post: success: {result.success}, byteCount: {result.byteCount}");
#endif
            if (!result.success) // If it wasn't successful, retry later.
            {
                SendCustomEventDelayedSeconds(nameof(RequestSerializationDelayed), 10f);
                requestSerializationDelayedCount++;
            }
            else if (ignoreNextSync)
            {
                // If it was successful, and we're ignoring the next (aka this) sync, unset the ignore flag and sync again as soon as possible.
                ignoreNextSync = false;
                SendCustomEventDelayedFrames(nameof(RequestSerializationDelayed), 1);
                requestSerializationDelayedCount++;
            }
        }

        public override void OnDeserialization()
        {
            if (ignoreNextSync)
            {
                ignoreNextSync = false;
                return;
            }
            ProcessSyncedActions(syncedActions1);
            ProcessSyncedActions(syncedActions2);
            ProcessSyncedActions(syncedActions3);
            ProcessSyncedActions(syncedActions4);
        }

        private void ProcessSyncedActions(ulong syncedActions)
        {
            if ((syncedActions & MetadataFlag) != 0UL)
            {
                ulong metadata = syncedActions ^ MetadataFlag; // remove metadata flag
                if ((metadata & ActionCountMetadataFlag) != 0UL)
                {
                    metadata ^= ActionCountMetadataFlag; // remove second flag
#if ChalkboardDebug
                    Debug.Log($"<dlt> someone (could be multiple people) is about to receive {(int)metadata} actions");
#endif
                    if (catchingUp)
                    {
                        currentReceivedActionIndex = 0f;
                        expectedReceivedActionsCount = (float)metadata;
                    }
                    else
                        somebodyIsCatchingUp = true;
                    return;
                }
                if (catchingUp)
                {
#if ChalkboardDebug
                    Debug.Log($"<dlt> we caught up with all actions that happened before we joined!");
#endif
                    StartCatchingUpWithQueue();
                    return;
                }
                somebodyIsCatchingUp = false;
                return;
            }
            if (!catchingUp)
                return;
            ProcessActions(syncedActions);
            if (progressBar != null)
                progressBar.value = (++currentReceivedActionIndex) / expectedReceivedActionsCount;
        }

        private void StartCatchingUpWithQueue()
        {
            catchingUp = false;
            catchingUpWithTheQueue = true;
            SendCustomEventDelayedFrames(nameof(CatchUpWithQueue), 1);
        }

        private void ProcessActions(ulong actions)
        {
            for (int i = 0; i < 3; i++)
            {
                int pointBits = (int)((actions >> (i * ActionBitCount)) & ActionBits);
                if (pointBits == IntUnusedAction)
                    break;
                int x = pointBits & IntAxisBits;
                int y = (pointBits >> AxisBitCount) & IntAxisBits;
                if (y == IntSpecialY)
                {
#if ChalkboardDebug
                    Debug.Log($"<dlt> processing switch to chalk id: {x - 1}");
#endif
                    receivedChalk = chalkboardManager.chalks[x - 1];
                }
                else
                {
#if ChalkboardDebug
                    Debug.Log($"<dlt> processing point x: {x}, y: {y} hasPrev: {((pointBits & IntPointHasPrev) != 0)}");
#endif
                    Vector2Int point = new Vector2Int(x, y);
                    if (receivedChalk == null)
                        Debug.LogWarning($"<dlt> processing point before receiving any switch to a chalk?!", this);
                    else if ((pointBits & IntPointHasPrev) != 0)
                        DrawLineInternal(receivedChalk, receivedPrevPoint, point);
                    else
                        DrawPointInternal(receivedChalk, point);
                    receivedPrevPoint = point;
                }
            }
            AddToAllActionsInternal(actions);
        }

        public void CatchUpWithQueue()
        {
#if ChalkboardDebug
            Debug.Log($"<dlt> CatchUpWithQueue {catchUpQueueIndex + 1}/{catchUpQueueCount + 1}");
#endif
            if (catchUpQueueIndex == catchUpQueueCount)
            {
#if ChalkboardDebug
                Debug.Log($"<dlt> we are fully caught up!");
#endif
                catchingUpWithTheQueue = false;
                catchUpQueue = null; // free that memory
                if (progressBar != null)
                    progressBar.gameObject.SetActive(false);
                return;
            }
            ProcessActions(catchUpQueue[catchUpQueueIndex++]);
            if (progressBar != null)
                progressBar.value = (float)catchUpQueueIndex / (float)catchUpQueueCount;
            SendCustomEventDelayedFrames(nameof(CatchUpWithQueue), 1);
        }

        public override void SerializeGameState(bool isExport, LockstepGameStateOptionsData exportOptions)
        {
        }

        public override string DeserializeGameState(bool isImport, uint importedDataVersion, LockstepGameStateOptionsData importOptions)
        {
            return null;
        }
    }
}
