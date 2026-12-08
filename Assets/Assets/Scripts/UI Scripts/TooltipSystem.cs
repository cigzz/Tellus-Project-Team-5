using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using WorldSim;

public class TooltipSystem : MonoBehaviour
{
    // container holding 4 strings: canvas UI name, header, explanation text, and linked Help Page
    // The body is not shown in the tooltip. It is kept as the source text for the guide page sections
    public struct Entry
    {
        public string objectName, title, body, helpPage;
        public Entry(string objectName, string title, string body, string helpPage)
        {
            this.objectName = objectName;
            this.title = title;
            this.body = body;
            this.helpPage = helpPage;
        }
    }

    // Page names under Options Menu > Setting Groups > Help Pages. NoPage hides the right-click hint
    const string GagesPage = "Gages";
    const string FiltersPage = "Filters";
    const string RegionInfo = "Region Info";
    const string TraitsPage = "Traits";
    const string EventsPage = "Events";
    const string NoPage = "";

    // EDIT TOOLTIP TEXT HERE
    // 1st is exact canvas name, 2nd is tooltip and guide section header, 3rd is guide section description, 4th is the Help Page right-click opens
    static readonly Entry[] Entries =
    {
        new Entry("CoverageBar", "Coverage",
            "The share of the planet your plants cover. The color shows how healthy their world is: red is danger, yellow is safe for now, green is thriving.",
            GagesPage),
        new Entry("Coverage%", "Coverage",
            "The share of the planet your plants cover. The color shows how healthy their world is: red is danger, yellow is safe for now, green is thriving.",
            GagesPage),
        new Entry("AvgTemperature", "Average Temperature",
            "The average temperature across the whole planet. Your plants grow best in a certain range, and too hot or too cold slows them down.",
            GagesPage),
        new Entry("AvgHumidity", "Average Humidity",
            "How much water vapor is in the air. Plants release water into the air, so more plants usually means more humidity.",
            GagesPage),
        new Entry("StabilityGoalBar", "Stability Goal",
            "Fills while your plants cover enough of the planet and stay in a comfortable temperature range. If either slips, the bar starts over. Fill it to win.",
            GagesPage),
        new Entry("InspectBar", "Region Info",
            "Hover over a tile to see its conditions. Every spot on the planet is different, so check where your plants are struggling.",
            RegionInfo),
        new Entry("RegionInfoIcon", "Region Info",
            "Hover over a tile to see its conditions. Every spot on the planet is different, so check where your plants are struggling.",
            RegionInfo),
        new Entry("Show/Hide", "Map Filters",
            "Open or close the map filters.",
            FiltersPage),
        new Entry("TempFilterButton", "Temperature Filter",
            "See which tiles are hot or cold. Select again to return to plant coverage.",
            FiltersPage),
        new Entry("WaterFilterButton", "Water Filter",
            "See where the ground is wetter or drier. Select again to return to plant coverage.",
            FiltersPage),
        new Entry("AlbedoFilterButton", "Albedo Filter",
            "See how much sunlight each tile reflects. Select again to return to plant coverage.",
            FiltersPage),
        new Entry("SuitabilityFilterButton", "Suitability Filter",
            "See how well each tile suits your plant. Red is harsh, yellow is livable, green is ideal. Select again to return to plant coverage.",
            FiltersPage),
        new Entry("BiomassFilterButton", "Biomass Filter",
            "See how much plant matter has grown on each tile. Darker tiles hold more. Select again to return to plant coverage.",
            FiltersPage),
        new Entry("Tick scroll bar", "Tick Speed",
            "Controls how fast time passes. Slow down to watch what is changing, speed up to see long-term results.",
            NoPage),
        new Entry("TraitsButton", "Traits",
            "Change your plant's traits using DNA. Different conditions need different traits.",
            TraitsPage),
    };

    static readonly Entry PauseTooltip = new Entry("", "Play / Pause",
        "Pause or resume time. While paused, the planet stops changing, so it is a good time to think.",
        NoPage);

    // Page used by tooltips that other scripts register, like the plant death alert
    public const string AlertHelpPage = EventsPage;

    public static TooltipSystem Instance { get; private set; }
    public bool IsVisible => shownOwner != null;
    const string EnabledPrefKey = "TooltipsEnabled";

    // Static so the setting survives scene reloads, when the TooltipSystem object is recreated
    static bool tooltipsEnabled = PlayerPrefs.GetInt(EnabledPrefKey, 1) == 1;
    public static bool TooltipsEnabled => tooltipsEnabled;

    public static void SetTooltipsEnabled(bool on)
    {
        tooltipsEnabled = on;
        PlayerPrefs.SetInt(EnabledPrefKey, on ? 1 : 0);
        PlayerPrefs.Save();

        if (!on && Instance != null) Instance.Hide();
    }

    public static void ToggleTooltips() => SetTooltipsEnabled(!tooltipsEnabled);

    [SerializeField] float showDelay = 1.5f;  // seconds of hovering before the tooltip appears
    [SerializeField] float hideDelay = 0.5f;  // seconds the pointer can be off the target and tooltip before it closes
    [SerializeField] float titleSize = 30f;   // header size. Panel size, colors and hint text are set on the prefab

    const string PrefabPath = "Tooltip"; // Assets/Assets/Resources/Tooltip.prefab

    Canvas canvas;
    RectTransform canvasRect, panel;
    CanvasGroup group;
    TextMeshProUGUI label;
    GameObject hint; // "Right-click to view in guide" line on the prefab
    InputSystemUIInputModule inputModule;

    // Options Menu objects used to open a guide page
    Transform optionsMenu, helpPages, guidePage;
    SquashStretchButton helpTabButton;
    // Keyed by Key(pageName) so "Region Info", "RegionInfo" and "region info " all match
    readonly Dictionary<string, SquashStretchButton> tocButtons = new Dictionary<string, SquashStretchButton>();

    readonly Dictionary<string, Entry> entriesByName = new Dictionary<string, Entry>();
    readonly Dictionary<GameObject, Entry> registered = new Dictionary<GameObject, Entry>();

    GameObject lastHovered;  // object under the pointer last frame
    GameObject hoverOwner;   // object with a tooltip under the pointer
    GameObject shownOwner;   // object whose tooltip is open
    Entry hoverEntry;
    float hoverTime, awayTime;

    // Ignores case, spaces and underscores so "Region Info", "RegionInfo" and "region_info " all match
    static string Key(string s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace(" ", "").Replace("_", "").Trim().ToLowerInvariant();

    // Rebind tooltips when starting or restarting a gameplay scene.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        EnsureInstance();
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => EnsureInstance();

    static void EnsureInstance()
    {
        if (Instance == null)
            new GameObject("TooltipSystem").AddComponent<TooltipSystem>();
    }

    // Gives any object a tooltip without adding a component to it. Calling again updates the text
    public static void Register(GameObject target, string title, string body, string helpPage)
    {
        if (Instance == null || target == null) return;
        Instance.registered[target] = new Entry(target.name, title, body, helpPage);
    }

    // Register as a shared instance
    void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    // Checks for canvases in the scene
    void Start()
    {
        foreach (Entry e in Entries) entriesByName[e.objectName] = e;

        canvas = FindUICanvas();
        if (canvas == null)
        {
            // If scene has no UI skip
            enabled = false;
            return;
        }

        canvasRect = canvas.GetComponent<RectTransform>();
        if (canvas.renderMode != RenderMode.ScreenSpaceOverlay && canvas.worldCamera == null)
            canvas.worldCamera = Camera.main;

        inputModule = EnsureEventSystem();
        RegisterPauseButton();
        FindOptionsMenu();
        CreatePanel();
    }

    // Pick the canvas with the most entries or the one on top so tooltips are displayed dynamically
    Canvas FindUICanvas()
    {
        Canvas best = null;
        int bestScore = -1;
        foreach (Canvas c in FindObjectsByType<Canvas>())
        {
            if (!c.isRootCanvas) continue; // Skip nested canvases like the traits menu's

            int score = 0;
            foreach (Transform t in c.GetComponentsInChildren<Transform>(true))
                if (entriesByName.ContainsKey(t.name)) score++;

            if (score > bestScore ||
                (score == bestScore && best != null && c.sortingOrder > best.sortingOrder))
            {
                best = c;
                bestScore = score;
            }
        }
        return best;
    }

    // Used to detect the mouse. Checks for an existing eventsystem and makes one if not
    InputSystemUIInputModule EnsureEventSystem()
    {
        EventSystem es = FindAnyObjectByType<EventSystem>();
        if (es == null)
            es = new GameObject("EventSystem").AddComponent<EventSystem>();

        var oldModule = es.GetComponent<StandaloneInputModule>();
        if (oldModule != null) Destroy(oldModule);

        var module = es.GetComponent<InputSystemUIInputModule>();
        if (module == null)
        {
            module = es.gameObject.AddComponent<InputSystemUIInputModule>();
            module.AssignDefaultActions();
        }
        return module;
    }

    // Several controls share the name "Button". Only the pause control calls TickEngine.TogglePaused.
    void RegisterPauseButton()
    {
        foreach (Button button in canvas.GetComponentsInChildren<Button>(true))
        {
            for (int i = 0; i < button.onClick.GetPersistentEventCount(); i++)
            {
                if (button.onClick.GetPersistentTarget(i) is TickEngine &&
                    button.onClick.GetPersistentMethodName(i) == nameof(TickEngine.TogglePaused))
                    registered[button.gameObject] = PauseTooltip;
            }
        }
    }

    // Spawns the tooltip prefab on the canvas
    void CreatePanel()
    {
        GameObject prefab = Resources.Load<GameObject>(PrefabPath);
        if (prefab == null)
        {
            Debug.LogWarning("TooltipSystem: Tooltip prefab missing from a Resources folder.");
            enabled = false;
            return;
        }

        GameObject go = Instantiate(prefab, canvas.transform, false);
        go.name = prefab.name;
        panel = (RectTransform)go.transform;
        group = go.GetComponent<CanvasGroup>();
        label = FindChild(panel, "Label").GetComponent<TextMeshProUGUI>();
        hint = FindChild(panel, "Hint").gameObject;

        HidePanel();
    }

    // Follows a chain of child names. Names may contain '/', like "Frame/Header", so Transform.Find is not used
    static Transform FindChild(Transform parent, params string[] names)
    {
        foreach (string childName in names)
        {
            if (parent == null) return null;

            Transform match = null;
            foreach (Transform child in parent)
            {
                if (child.name == childName)
                {
                    match = child;
                    break;
                }
            }
            parent = match;
        }
        return parent;
    }

    void FindOptionsMenu()
    {
        optionsMenu = FindOptionsMenuRoot();
        helpPages = FindChild(optionsMenu, "Setting Groups", "Help Pages");
        // The Options Menu now lives on its own canvas, so look through every root canvas
        Transform FindOptionsMenuRoot()
        {
            // main canvas first, in case it is ever moved back
            Transform found = FindChild(canvas.transform, "Options Menu");
            if (found != null) return found;

            foreach (Canvas c in FindObjectsByType<Canvas>(FindObjectsInactive.Include))
            {
                if (!c.isRootCanvas) continue;
                found = FindChild(c.transform, "Options Menu");
                if (found != null) return found;
            }

            Debug.LogWarning("TooltipSystem: Options Menu not found under any canvas.");
            return null;
        }

        Transform helpTab = FindChild(optionsMenu, "Tabs", "Help Button", "Button");
        if (helpTab != null) helpTabButton = helpTab.GetComponent<SquashStretchButton>();

        // Each table of contents entry is named after its page
        Transform toc = FindChild(optionsMenu, "Setting Groups", "Help", "TOC");
        if (toc == null)
        {
            Debug.LogWarning("TooltipSystem: Options Menu > Setting Groups > Help > TOC not found.");
            return;
        }

        foreach (SquashStretchButton entry in toc.GetComponentsInChildren<SquashStretchButton>(true))
        {
            // Register under the button's own name and every ancestor up to the TOC,
            // so the entry is found however deeply it is nested
            for (Transform t = entry.transform; t != null && t != toc; t = t.parent)
            {
                string k = Key(t.name);
                if (!tocButtons.ContainsKey(k)) tocButtons[k] = entry;
            }
        }

        Debug.Log("[Tooltip] TOC keys: " + string.Join(", ", tocButtons.Keys));
    }

    // Links the tooltip to the entry's Help Page, and hides the right-click hint when there is no page
    void ConfigureGuideLink(string pageName)
    {
        guidePage = null;

        if (!string.IsNullOrEmpty(pageName) && helpTabButton != null && helpPages != null)
        {
            // Find the page ignoring case/spaces
            foreach (Transform page in helpPages)
            {
                if (Key(page.name) == Key(pageName))
                {
                    guidePage = page;
                    break;
                }
            }

            if (guidePage == null)
            {
                Debug.LogWarning($"TooltipSystem: no page named '{pageName}' under Help Pages.");
            }
            else if (!tocButtons.ContainsKey(Key(guidePage.name)))
            {
                Debug.LogWarning($"TooltipSystem: no TOC entry whose parent is named '{pageName}'.");
                guidePage = null;
            }
        }

        hint.SetActive(guidePage != null);
    }

    // Right-click: runs the same toggles as pressing the Help tab and then the page's table of contents entry,
    // so the page opens with its own Title, Next, Previous and Home buttons
    void OpenGuidePage()
    {
        if (guidePage == null) return;

        // Close any page left open so only the linked page shows
        foreach (Transform page in helpPages)
            page.gameObject.SetActive(false);

        // The menu's own canvas has to be on too, now that it isn't inside the main canvas
        Canvas menuCanvas = optionsMenu.GetComponentInParent<Canvas>(true);
        if (menuCanvas != null)
        {
            menuCanvas.gameObject.SetActive(true);
            menuCanvas.enabled = true;
        }
        SetActive(optionsMenu, true);
        helpTabButton.onFinished.Invoke();
        tocButtons[Key(guidePage.name)].onFinished.Invoke();

        Hide();
    }

    static void SetActive(Transform target, bool on)
    {
        if (target != null) target.gameObject.SetActive(on);
    }

    // Closes the tooltip. The pointer has to move to another object before a tooltip can open again
    public void Hide()
    {
        HidePanel();
        hoverOwner = null;
    }

    void HidePanel()
    {
        shownOwner = null;
        if (group == null) return;
        group.alpha = 0f;
        group.blocksRaycasts = false;
        group.interactable = false;
    }

    // Reads what the UI input module already hit under the mouse, so no extra raycast or target component is needed
    void Update()
    {
        if (panel == null || inputModule == null || Mouse.current == null) return;

        // Tooltips turned off: close anything open and skip all hover logic
        if (!tooltipsEnabled)
        {
            if (shownOwner != null || hoverOwner != null) Hide();
            return;
        }

        GameObject hovered = inputModule.GetLastRaycastResult(Mouse.current.deviceId).gameObject;

        // Only search parents when the hovered object changes
        if (hovered != lastHovered)
        {
            lastHovered = hovered;

            GameObject owner;
            if (shownOwner != null && hovered != null && hovered.transform.IsChildOf(panel))
                owner = shownOwner; // pointer is on the open tooltip, so it counts as still hovering
            else
                owner = FindOwner(hovered, out hoverEntry);

            if (owner != hoverOwner)
            {
                hoverOwner = owner;
                hoverTime = 0f;
            }
        }

        // Static once shown: stays in place until the pointer is off the target and tooltip for hideDelay
        if (shownOwner != null)
        {
            if (Mouse.current.rightButton.wasPressedThisFrame && guidePage != null)
            {
                OpenGuidePage();
                return;
            }

            if (hoverOwner == shownOwner) awayTime = 0f;
            else awayTime += Time.unscaledDeltaTime;

            if (awayTime >= hideDelay) HidePanel();
            return;
        }

        if (hoverOwner == null) return;

        hoverTime += Time.unscaledDeltaTime; // works even if the game is paused
        if (hoverTime >= showDelay) Display(hoverOwner, hoverEntry);
    }

    // Walks up from the hovered object until it finds one with a tooltip
    GameObject FindOwner(GameObject hovered, out Entry entry)
    {
        entry = default;
        if (hovered == null || !hovered.transform.IsChildOf(canvas.transform)) return null;

        for (Transform t = hovered.transform; t != null; t = t.parent)
        {
            if (registered.TryGetValue(t.gameObject, out entry)) return t.gameObject;
            if (entriesByName.TryGetValue(t.name, out entry)) return t.gameObject;
        }
        return null;
    }

    // Shows the header and, when a guide page is linked, the right-click hint. The body is only used by the guide
    void Display(GameObject owner, Entry entry)
    {
        Debug.Log($"Tooltip owner='{owner.name}' title='{entry.title}' helpPage='{entry.helpPage}'", owner);
        shownOwner = owner;
        awayTime = 0f;

        label.text = $"<b><size={titleSize}>{entry.title}</size></b>";
        ConfigureGuideLink(entry.helpPage);
        LayoutRebuilder.ForceRebuildLayoutImmediate(panel); // fit the box to the new text before placing it
        PlaceNearCursor();

        panel.SetAsLastSibling(); // draw on top of everything
        group.alpha = 1f;
        group.blocksRaycasts = true; // pointer over the tooltip counts as still hovering
    }

    // Places the box beside the mouse once. It does not follow the mouse after this
    void PlaceNearCursor()
    {
        Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRect, Mouse.current.position.ReadValue(), cam, out Vector2 local))
            return;

        Rect r = canvasRect.rect;
        Vector2 size = panel.rect.size;
        Vector2 cursor = local - r.center;
        const float gap = 24f;

        Vector2 pos = new Vector2(cursor.x + gap, cursor.y - gap);

        // Flips to other side if it runs off the edge
        if (pos.x + size.x > r.width * 0.5f) pos.x = cursor.x - gap - size.x;
        if (pos.y - size.y < -r.height * 0.5f) pos.y = cursor.y + gap + size.y;

        // Forces box to stay inside the canvas
        pos.x = Mathf.Clamp(pos.x, -r.width * 0.5f, r.width * 0.5f - size.x);
        pos.y = Mathf.Clamp(pos.y, -r.height * 0.5f + size.y, r.height * 0.5f);

        panel.anchoredPosition = pos;
    }
}
