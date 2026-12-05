using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

namespace WorldSim
{
    public enum TileInspectorMode { Standard, Debug } // defines inspection modes, debug shows all field data and standard has a defined list for the player
    public class TileInspector : MonoBehaviour
    {
        public KeyCode DebugToggleKey = KeyCode.P; // key that switches between Standard and Debug mode
        public KeyCode ShowTextKey = KeyCode.I;    // key that shows or hides the debug tooltip text (hidden at start)
        [Header("Timing")] // inspector heading
        public float HoverDelay = 1.5f;       // seconds of hovering before the tooltip appears
        public float RefreshInterval = 0.25f; // how often shown data is re-read while hovering

        [Header("Mode")] // inspector heading
        public TileInspectorMode Mode = TileInspectorMode.Standard; // current inspection mode
        [SerializeField] string[] standardFields = { "water", "plantGrowth", "temperature" }; // fields shown in Standard mode

        [Header("Region")] // inspector heading
        [Tooltip("Cells on each side of the hovered cell. 1 = a 3x3 region.")]
        [SerializeField, Min(0)] int regionRadius = 1;
        [SerializeField] Color outlineColor = Color.red;
        [Tooltip("Outline line width as a fraction of one cell.")]
        [SerializeField, Range(0.02f, 0.5f)] float outlineWidth = 0.1f;
        [Tooltip("Thinnest the outline gets on screen, in pixels, so it stays visible when zoomed out.")]
        [SerializeField, Min(1f)] float outlineMinPixels = 3f;
        [Tooltip("Draw order on the tilemap's sorting layer. Higher draws on top.")]
        [SerializeField] int outlineSortingOrder = 100;
        [Tooltip("UI panels that block hovering, so resting the mouse on them keeps the current region (e.g. the Region info bar).")]
        [SerializeField] RectTransform[] hoverBlockingPanels;

        [Header("References")] // inspector heading
        [SerializeField] TickEngine tickEngine; // reference to main simulation tick engine
        [SerializeField] Tilemap tilemap;   // only used to convert a mouse position into a grid cell
        [SerializeField] Text displayText;  // optional: assign a UI Text to auto-display the tooltip
        Vector2Int hoveredCell; // holds coords for currently hovered cell
        bool isHoveringACell;
        bool tooltipVisible;
        bool showText; // debug text stays hidden until ShowTextKey is pressed
        float hoverTimer; // hover delay interval
        float refreshTimer; // data refresh interval

        public bool HasRegion { get; private set; } // true once a region has been picked by left-clicking
        Vector2Int regionCenter;
        SpriteRenderer regionOutline;
        WorldBootstrap bootstrap;
        PlantPlacer plantPlacer;

        void Awake()
        {
            bootstrap = FindAnyObjectByType<WorldBootstrap>();
            plantPlacer = FindAnyObjectByType<PlantPlacer>();
            if (displayText != null) displayText.gameObject.SetActive(false);
            CreateRegionOutline();
        }

        void Update()
        {
            // toggle between Standard and Debug mode when the shortcut key is pressed
            if (Input.GetKeyDown(DebugToggleKey))
            {
                Mode = Mode == TileInspectorMode.Standard ? TileInspectorMode.Debug : TileInspectorMode.Standard;
                refreshTimer = RefreshInterval; // makes an open tooltip update right away with the new mode
            }

            if (Input.GetKeyDown(ShowTextKey))
            {
                showText = !showText;
                if (!showText) Hide();
            }

            if (tickEngine.Grid == null) return;

            if (HasRegion) UpdateOutlineThickness();

            Vector2Int? cellUnderMouse = GetCellUnderMouse();

            if (cellUnderMouse != null && Input.GetMouseButtonDown(0) && PlantsExist() && !ClickBlockedByUI())
                SelectRegion(cellUnderMouse.Value);

            if (cellUnderMouse == null)
            {
                ResetHover();
                return;
            }

            if (!isHoveringACell || cellUnderMouse.Value != hoveredCell)
            {
                // after moving, restart the hover timer and hide until it's held again
                hoveredCell = cellUnderMouse.Value;
                isHoveringACell = true;
                hoverTimer = 0f;
                refreshTimer = 0f;
                Hide();
                return;
            }

            hoverTimer += Time.deltaTime;
            if (hoverTimer < HoverDelay) return;

            if (!showText) return;

            refreshTimer += Time.deltaTime;
            if (tooltipVisible && refreshTimer < RefreshInterval) return; // not time to re-read data yet
            refreshTimer = 0f;

            Show(BuildText(tickEngine.Grid, hoveredCell.x, hoveredCell.y));
        }

        // Average of a field over the selected region. A field that does not exist yet counts as 0.
        public bool TryGetRegionAverage(string fieldName, out float average)
        {
            average = 0f;
            WorldGrid grid = tickEngine.Grid;
            if (!HasRegion || grid == null) return false;
            if (!grid.HasField(fieldName)) return true;

            float[] values = grid.GetField(fieldName);
            float sum = 0f;
            int count = 0;

            for (int dy = -regionRadius; dy <= regionRadius; dy++)
            {
                int y = regionCenter.y + dy;
                if (y < 0 || y >= grid.Height) continue; // no rows past the poles

                for (int dx = -regionRadius; dx <= regionRadius; dx++)
                {
                    int x = (regionCenter.x + dx + grid.Width) % grid.Width; // x wraps around the planet
                    sum += values[grid.Index(x, y)];
                    count++;
                }
            }

            average = sum / count;
            return true;
        }

        // Coverage only updates on a sim tick, so the click that plants the first seed still reads 0.
        bool PlantsExist()
        {
            PlantModel model = bootstrap != null ? bootstrap.Model : null;
            return model != null && model.Stats.Coverage > 0f;
        }

        // Same rules as planting: buttons, sliders, the field guide and the evolution menu win over the map.
        bool ClickBlockedByUI()
        {
            return plantPlacer != null && plantPlacer.PointerBlockedByUI(out _);
        }

        void SelectRegion(Vector2Int cell)
        {
            regionCenter = cell;
            HasRegion = true;
            regionOutline.transform.localPosition = tilemap.GetCellCenterLocal(new Vector3Int(cell.x, cell.y, 0));
            UpdateOutlineThickness();
            regionOutline.gameObject.SetActive(true);
        }

        // Builds a red square outline sprite sized to the region. It stays hidden until a region is picked.
        void CreateRegionOutline()
        {
            // 3x3 texture: solid edge pixels, clear center pixel
            var texture = new Texture2D(3, 3) { filterMode = FilterMode.Point };
            Color[] pixels = new Color[9];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Color.white;
            pixels[4] = Color.clear;
            texture.SetPixels(pixels);
            texture.Apply();

            // One edge pixel is one unit wide. UpdateOutlineThickness scales it to the line width.
            Vector4 border = new Vector4(1, 1, 1, 1);
            Sprite sprite = Sprite.Create(texture, new Rect(0, 0, 3, 3), new Vector2(0.5f, 0.5f), 1f, 0, SpriteMeshType.FullRect, border);

            var outlineObject = new GameObject("RegionOutline");
            outlineObject.transform.SetParent(tilemap.transform, false);

            regionOutline = outlineObject.AddComponent<SpriteRenderer>();
            regionOutline.sprite = sprite;
            regionOutline.drawMode = SpriteDrawMode.Sliced;
            regionOutline.color = outlineColor;
            regionOutline.sortingOrder = outlineSortingOrder;

            var tilemapRenderer = tilemap.GetComponent<TilemapRenderer>();
            if (tilemapRenderer != null) regionOutline.sortingLayerID = tilemapRenderer.sortingLayerID;

            outlineObject.SetActive(false);
        }

        // Line width is outlineWidth of a cell, but never thinner than outlineMinPixels on screen.
        void UpdateOutlineThickness()
        {
            float worldUnitsPerPixel = Camera.main.orthographicSize * 2f / Screen.height;
            float minLineWidth = outlineMinPixels * worldUnitsPerPixel / tilemap.transform.lossyScale.x; // in tilemap units
            float lineWidth = Mathf.Max(outlineWidth * tilemap.cellSize.x, minLineWidth);

            // Scaling the outline thickens its border; dividing the size by the same amount keeps it the region's size.
            // One line width is added on each side so the border sits outside the region's cells.
            int cellsAcross = regionRadius * 2 + 1;
            Vector2 regionSize = new Vector2(cellsAcross * tilemap.cellSize.x, cellsAcross * tilemap.cellSize.y);
            Vector2 outlineSize = regionSize + new Vector2(lineWidth * 2f, lineWidth * 2f);
            regionOutline.transform.localScale = new Vector3(lineWidth, lineWidth, 1f);
            regionOutline.size = outlineSize / lineWidth;
        }

        Vector2Int? GetCellUnderMouse()
        {
            if (PointerOverBlockingPanel()) return null;

            Vector3 worldPoint = Camera.main.ScreenToWorldPoint(Input.mousePosition);
            Vector3Int cell = tilemap.WorldToCell(worldPoint);

            WorldGrid grid = tickEngine.Grid;
            if (cell.x < 0 || cell.x >= grid.Width || cell.y < 0 || cell.y >= grid.Height)
                return null;

            return new Vector2Int(cell.x, cell.y);
        }

        bool PointerOverBlockingPanel()
        {
            foreach (RectTransform panel in hoverBlockingPanels)
            {
                if (panel == null || !panel.gameObject.activeInHierarchy) continue;

                // Overlay canvases need no camera; camera-space canvases use their own camera.
                Canvas canvas = panel.GetComponentInParent<Canvas>();
                Camera uiCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;

                if (RectTransformUtility.RectangleContainsScreenPoint(panel, Input.mousePosition, uiCamera))
                    return true;
            }
            return false;
        }

        string BuildText(WorldGrid grid, int x, int y)
        {
            int index = grid.Index(x, y);
            var sb = new StringBuilder();
            sb.Append($"({x}, {y}), ");

            IEnumerable<string> fieldsToShow = Mode == TileInspectorMode.Debug ? grid.FieldNames : standardFields; 

            foreach (string fieldName in fieldsToShow)
            {
                if (!grid.HasField(fieldName)) continue; // not created yet (e.g. no plant ever placed here)
                float value = grid.GetField(fieldName)[index];
                sb.Append($"{fieldName}: {value:0.00}, ");
            }

            return ((sb.ToString())[..^2]);
        }

        void Show(string text) // show tooltip
        {
            tooltipVisible = true;
            if (displayText != null)
            {
                displayText.gameObject.SetActive(true);
                displayText.text = text;
            }
        }

        void Hide() // hide tooltip
        {
            if (!tooltipVisible) return;
            tooltipVisible = false;
            if (displayText != null) displayText.gameObject.SetActive(false);
        }

        void ResetHover()
        {
            isHoveringACell = false;
            hoverTimer = 0f;
            Hide();
        }
    }
}
