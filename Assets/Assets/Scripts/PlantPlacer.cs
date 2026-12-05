using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

namespace WorldSim
{
    // Lets the player click a tile to plant the first seed. Works with the plant model in PlantModel.cs.
    // Only one plant can be placed; after that it spreads on its own. If the whole colony dies out, the player
    // can plant again (otherwise a dead planet could never be restarted).
    //
    // A click is ignored, with a line in the Console saying why, when it lands on a button or slider, when the
    // evolution menu is open, or when the tile is too harsh for a seedling to survive (that case also shows an
    // on-screen message and does NOT use up the seed). A valid tile is marked and moved beside a Yes/No menu first.
    public class PlantPlacer : MonoBehaviour
    {
        [SerializeField] TickEngine tickEngine;
        [SerializeField] Tilemap tilemap; // converts a click into a grid cell and holds the marker
        [SerializeField] MapZoom mapZoom;
        [SerializeField] Canvas uiCanvas; // the Yes/No menu and message are spawned here
        [SerializeField] PlantPlacerConfirmation confirmationPrefab;
        [SerializeField] PlantPlacerNotification notificationPrefab;
        [SerializeField] Color markerColor = new Color(1f, 0f, 0f, 0.6f);

        [Header("Close-up of the picked tile")]
        [Tooltip("Grid scale used while the Yes/No menu is open. The old zoom comes back afterwards.")]
        [SerializeField] float pickZoomGridScale = 13f;
        [SerializeField] Sprite arrowSprite; // drawn pointing down at the marker
        [Tooltip("Arrow height, measured in tiles.")]
        [SerializeField] float arrowSizeInTiles = 1.5f;
        [Tooltip("Space between the marker and the arrow tip, measured in tiles.")]
        [SerializeField] float arrowGapInTiles = 0.5f;

        PlantModel model;
        readonly List<RaycastResult> uiHits = new List<RaycastResult>();
        SpriteRenderer marker;
        PlantPlacerConfirmation confirmation;
        PlantPlacerNotification notification;

        public bool HasPlanted => LastPlantedTile.HasValue;
        internal int? LastPlantedTile { get; private set; }

        void Awake()
        {
            CreateMarker();

            // Spawned from the prefabs so they are not kept in the scene. Each one hides itself in its own Awake.
            confirmation = Instantiate(confirmationPrefab, uiCanvas.transform, false);
            confirmation.name = confirmationPrefab.name;
            notification = Instantiate(notificationPrefab, uiCanvas.transform, false);
            notification.name = notificationPrefab.name;
        }

        void Update()
        {
            if (!Input.GetMouseButtonDown(0) || confirmation.IsOpen) return;

            WorldGrid grid = tickEngine.Grid;
            if (grid == null) return; // grid not created yet

            if (!EnsureModel())
            {
                Debug.LogWarning("[PlantPlacer] Click ignored: no WorldBootstrap with a plant model was found.");
                return;
            }

            if (PointerBlockedByUI(out string blocker))
            {
                Debug.Log($"[PlantPlacer] Click ignored: UI in the way ({blocker}).");
                return;
            }

            if (HasAnyPlant(grid)) return; // one plant at a time; it spreads on its own

            if (!TryGetPointerTile(grid, out int index, out Vector3Int cell)) return;
            float suitability = grid.GetField("suitability")[index];
            if (!model.CanGrowAt(suitability))
            {
                float temperature = grid.GetField("temperature")[index];
                Debug.Log($"[PlantPlacer] Click ignored: ({cell.x}, {cell.y}) is too harsh, suitability {suitability:0.00}, {temperature:0.0} C.");
                notification.Show(temperature < 10f
                    ? "Too cold to grow here. Try a tile nearer the middle of the map."
                    : "Nothing can grow on this tile right now. Try another one.");
                return;
            }

            AskToPlant(grid, index, cell);
        }

        // Zooms in on the tile and centers it in the left half of the screen beside the menu, then puts the map back.
        void AskToPlant(WorldGrid grid, int index, Vector3Int cell)
        {
            Vector3 tileWorld = tilemap.GetCellCenterWorld(cell);
            Vector2 startScreen = Camera.main.WorldToScreenPoint(tileWorld);
            Vector2 leftHalfCenter = new Vector2(Screen.width * 0.25f, Screen.height * 0.5f);
            float startGridScale = mapZoom.transform.localScale.x;

            mapZoom.InputLocked = true;
            mapZoom.ZoomToGridScale(pickZoomGridScale, tileWorld);
            mapZoom.MoveMapTo(tileWorld, leftHalfCenter);
            marker.transform.localPosition = tilemap.GetCellCenterLocal(cell);
            marker.gameObject.SetActive(true);

            confirmation.Open(confirmed =>
            {
                marker.gameObject.SetActive(false);
                Vector3 pickedTileWorld = tilemap.GetCellCenterWorld(cell);
                mapZoom.ZoomToGridScale(startGridScale, pickedTileWorld);
                mapZoom.MoveMapTo(pickedTileWorld, startScreen);
                mapZoom.InputLocked = false;

                // SeedTile takes the seedling's carbon from the air so the planet's carbon total stays constant.
                if (confirmed && model.SeedTile(grid, index))
                {
                    LastPlantedTile = index;
                    Debug.Log($"[PlantPlacer] Planted at ({cell.x}, {cell.y}).");
                }
            });
        }

        // One-cell red square drawn above the tilemap. Hidden until a tile is picked.
        void CreateMarker()
        {
            var markerObject = new GameObject("PlantPlacerMarker");
            markerObject.transform.SetParent(tilemap.transform, false);
            markerObject.transform.localScale = tilemap.cellSize;

            marker = markerObject.AddComponent<SpriteRenderer>();
            marker.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            marker.color = markerColor;
            marker.sortingLayerID = tilemap.GetComponent<TilemapRenderer>().sortingLayerID;
            marker.sortingOrder = 101; // above the TileInspector region outline

            if (arrowSprite != null) CreateArrow();
            else Debug.LogWarning("[PlantPlacer] No Arrow Sprite assigned, so no arrow is drawn above the marker.");

            markerObject.SetActive(false);
        }

        // Child of the marker, so it shows and hides with it. In the marker's space 1 unit = 1 tile.
        void CreateArrow()
        {
            var arrowObject = new GameObject("PlantPlacerArrow");
            arrowObject.transform.SetParent(marker.transform, false);

            var arrow = arrowObject.AddComponent<SpriteRenderer>();
            arrow.sprite = arrowSprite;
            arrow.sortingLayerID = marker.sortingLayerID;
            arrow.sortingOrder = marker.sortingOrder + 1;

            float spriteSize = Mathf.Max(arrowSprite.bounds.size.x, arrowSprite.bounds.size.y);
            float arrowScale = arrowSizeInTiles / spriteSize;
            float markerTop = 0.5f;
            arrowObject.transform.localScale = new Vector3(arrowScale, arrowScale, 1f);
            arrowObject.transform.localPosition = new Vector3(0f, markerTop + arrowGapInTiles + arrowSizeInTiles / 2f, 0f);
            arrowObject.transform.localRotation = Quaternion.Euler(0f, 0f, -90f); // the sprite points right; turn it to point down
        }

        internal bool TryReadPointerTile(out int index)
        {
            index = -1;
            WorldGrid grid = tickEngine.Grid;
            return grid != null && !PointerBlockedByUI(out _) && TryGetPointerTile(grid, out index, out _);
        }

        bool TryGetPointerTile(WorldGrid grid, out int index, out Vector3Int cell)
        {
            index = -1;
            cell = default;
            Camera camera = Camera.main;
            if (camera == null || tilemap == null) return false;

            cell = tilemap.WorldToCell(camera.ScreenToWorldPoint(Input.mousePosition));
            if (cell.x < 0 || cell.x >= grid.Width || cell.y < 0 || cell.y >= grid.Height) return false;

            index = grid.Index(cell.x, cell.y);
            return true;
        }

        bool EnsureModel()
        {
            if (model != null) return true;
            var boot = GetComponent<WorldBootstrap>();
            if (boot == null) boot = FindFirstObjectByType<WorldBootstrap>();
            if (boot != null) model = boot.Model;
            return model != null;
        }

        static bool HasAnyPlant(WorldGrid grid)
        {
            float[] biomass = grid.GetField("biomass");
            for (int i = 0; i < biomass.Length; i++)
                if (biomass[i] > 0f) return true;
            return false;
        }

        // Interactive controls and the field guide surface take priority over the map.
        internal bool PointerBlockedByUI(out string blocker)
        {
            blocker = null;

            var menu = FindFirstObjectByType<EvolutionMenu>();
            if (menu != null && menu.IsOpen)
            {
                blocker = "evolution menu";
                return true;
            }

            EventSystem es = EventSystem.current;
            if (es == null) return false;

            var data = new PointerEventData(es) { position = Input.mousePosition };
            uiHits.Clear();
            es.RaycastAll(data, uiHits);
            foreach (RaycastResult hit in uiHits)
            {
                if (hit.gameObject.GetComponentInParent<Selectable>() != null ||
                    hit.gameObject.GetComponentInParent<GameplayTutorial>() != null)
                {
                    blocker = hit.gameObject.name;
                    return true;
                }
            }
            return false;
        }
    }
}
