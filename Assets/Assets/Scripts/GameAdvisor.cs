using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace WorldSim
{
    // In-game narrator. Watches the simulation while the player plays and posts short messages on the right side of
    // the screen: what just happened ("First life!", "Drought is setting in") and what to do about it, including
    // which trait change to buy and whether it can be afforded yet.
    // Every message is also written to a scrollable event log, stamped with the world clock time. The log builds
    // inside a panel named EventLogPanel (or the Log Container field) when there is one, otherwise in the bottom-right.
    //
    // Setup: put this script on the root of your prefab, with this hierarchy:
    //   Game Advisor        (Canvas, CanvasScaler, GraphicRaycaster, GameAdvisor)
    //     Advisor Panel     (Image)
    //       Accent          (Image)
    //       Title           (TMP_Text)
    //       Text            (TMP_Text)
    // Save the prefab as Assets/Resources/GameAdvisor.prefab and it is spawned into any scene that has a
    // WorldBootstrap. Or drop the prefab into a scene by hand. If no prefab is found, the UI is built in code.
    // Set GameAdvisor.AutoCreate = false (e.g. from a settings menu) to turn it off.
    public sealed class GameAdvisor : MonoBehaviour
    {
        public static bool AutoCreate = true;
        public static bool PopupsEnabled = true; // toggled by AdvisorPopupToggle; the event log keeps recording either way
        const string PrefabResource = "GameAdvisor"; // Resources/GameAdvisor.prefab

        const float PollInterval = 0.5f;     // seconds between checks (real time, works while paused)
        const float MinShowTime = 6f;
        const float SecondsPerWord = 0.32f;
        const float FadeTime = 0.4f;
        const float ReminderCooldown = 60f;  // repeatable tips (unspent DNA, heat, cold...) wait at least this long
        const int MaxQueue = 4;

        const int MaxLogEntries = 200;       // oldest log lines are dropped past this
        const float LogFollowDistance = 30f; // pixels from the bottom that still count as "following" the log
        const string LogContainerName = "EventLogPanel"; // name searched for when logContainer is empty

        enum Tone { Info, Good, Warning }

        struct Message
        {
            public string Title, Body;
            public Tone Tone;
        }

        // --- wiring
        WorldBootstrap world;
        PlantPlacer planter;
        PlantModel model;

        // --- canvas
        [Header("Canvas")]
        [SerializeField] int sortingOrder = 8; // raise this if tiles still draw over the popup. Must be higher than the grid's canvas

        // --- popup references. Left empty, they are found by child name: Advisor Panel / Accent / Title / Text
        [Header("Popup (auto-found by name if empty)")]
        [SerializeField] Image panel;
        [SerializeField] Image accent;
        [SerializeField] TMP_Text titleText;
        [SerializeField] TMP_Text bodyText;

        // --- popup, only used when no prefab hierarchy is found and the popup is built in code
        [Header("Popup (fallback only)")]
        [SerializeField] Vector2 popupPosition = new Vector2(-480f, 40f); // offset from the right-middle anchor; more negative = further left
        [SerializeField] Vector2 popupSize = new Vector2(560f, 230f);
        [SerializeField] float titleFontSize = 30f;
        [SerializeField] float bodyFontSize = 24f;
        [SerializeField] float bodyFontMin = 17f;

        // --- UI
        CanvasGroup group;
        readonly Queue<Message> queue = new Queue<Message>();
        float showUntil, fadeStart = -1f;
        bool showing;

        // --- event log
        [Header("Event Log")]
        [SerializeField] bool includeDetailsInLog = false; // also writes each message's longer advice under its log line
        // Optional: an existing panel in your own canvas to build the log inside. Leave empty to use the corner panel
        [SerializeField] RectTransform logContainer;
        [SerializeField] float logFontSize = 21f;
        static readonly Color StampColor = new Color(0.62f, 0.72f, 0.72f);
        ScrollRect logScroll;
        TMP_Text logText;
        readonly List<string> logLines = new List<string>();
        bool scrollPending;

        // --- what has already been said
        readonly HashSet<string> said = new HashSet<string>();
        readonly Dictionary<string, float> lastSaid = new Dictionary<string, float>();
        int[] knownTiers;   // tiers as of the last Changed event, to spot which trait moved
        float nextPoll, startTime;
        int peakOccupied, lastOccupied, lives;
        bool wasDrought, hadLife;

        // ------------------------------------------------------------------ setup

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!AutoCreate) return;
            var boot = FindAnyObjectByType<WorldBootstrap>();
            if (boot == null || boot.gameObject.scene != scene) return;
            if (FindAnyObjectByType<GameAdvisor>() != null) return;

            GameObject go;
            GameAdvisor prefab = Resources.Load<GameAdvisor>(PrefabResource);
            if (prefab != null)
            {
                go = Instantiate(prefab.gameObject);
                go.name = "GameAdvisor";
            }
            else
            {
                // no prefab in Resources: build a bare canvas and let BuildPanel create the popup in code
                go = new GameObject("GameAdvisor", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                go.AddComponent<GameAdvisor>();
            }
            SceneManager.MoveGameObjectToScene(go, scene);
        }

        void Start()
        {
            world = FindAnyObjectByType<WorldBootstrap>();
            if (world == null) { enabled = false; return; }
            planter = world.GetComponent<PlantPlacer>();
            if (planter == null) planter = FindAnyObjectByType<PlantPlacer>();

            // put the advisor under the scene's Canvas, whichever spawner created it
            GameObject sceneCanvas = GameObject.Find("Canvas");
            if (sceneCanvas != null) transform.SetParent(sceneCanvas.transform, false);

            BuildPanel();
            startTime = Time.unscaledTime;
        }

        void OnDestroy()
        {
            if (model != null) model.TraitUpgrades.Changed -= OnTraitsChanged;
        }

        // ------------------------------------------------------------------ main loop

        void Update()
        {
            UpdateDisplay();

            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + PollInterval;

            if (model == null)
            {
                model = world != null ? world.Model : null; // created in WorldBootstrap.Start
                if (model == null) return;
                knownTiers = model.TraitUpgrades.Tiers.ToArray();
                model.TraitUpgrades.Changed += OnTraitsChanged;
            }

            Watch();
        }

        // Scrolls the log to its newest line once the layout has grown to fit it
        void LateUpdate()
        {
            if (!scrollPending || logScroll == null) return;
            scrollPending = false;

            LayoutRebuilder.ForceRebuildLayoutImmediate(logText.rectTransform);
            if (logText.rectTransform.rect.height > logScroll.viewport.rect.height)
                logScroll.verticalNormalizedPosition = 0f;
        }

        void Watch()
        {
            PlantStats s = model.Stats;
            WaterStats w = WaterSystem.Latest;
            TraitsModel upgrades = model.TraitUpgrades;
            // PlantPlacer flags the very first seed before stats catch up; after that, live tile counts decide.
            bool planted = s.Occupied > 0 || (lives == 0 && planter != null && planter.HasPlanted);
            float since = Time.unscaledTime - startTime;

            // --- before the first seed
            if (!planted && !hadLife)
            {
                if (since > 4f && FindAnyObjectByType<GameplayTutorial>() == null)
                    SayOnce("intro", Tone.Info, "A barren world",
                        "Nothing lives here yet. Turn on the Temperature or Water filter and look for warm, damp lowland near the middle of the map, then left-click to plant one seed.");
                if (since > 45f)
                    SayOnce("intro-nudge", Tone.Info, "Still waiting for life",
                        "Tip: valleys collect runoff and stay wetter than peaks. A warm valley near the equator is the safest first tile.");
                return;
            }

            // --- first life (and later replants)
            if (planted && !hadLife)
            {
                hadLife = true;
                lives++;
                if (lives == 1)
                    Say(Tone.Good, "First life!",
                        "A single seedling has taken root. Leave time running: it spreads on its own to neighbouring tiles that suit it. Growing plants earn DNA, which you spend in Traits.");
                else
                    Say(Tone.Good, "Life returns",
                        "A new seedling is in the ground. This time, check the filters for the warmest, wettest ground before it spreads.");
            }

            // --- extinction
            if (hadLife && s.Occupied == 0 && lastOccupied > 0)
            {
                hadLife = false;
                peakOccupied = 0;
                Say(Tone.Warning, "The colony died out",
                    "Every plant is gone. You can plant again: pick a warmer, wetter tile, and consider spending DNA on traits that suit the planet first.");
                lastOccupied = 0;
                return;
            }
            if (s.Occupied == 0) { lastOccupied = 0; return; }

            // --- growth milestones
            if (s.Occupied >= 10) SayOnce("spreading", Tone.Good, "It's spreading",
                "Your plants have claimed their first patch of ground. Spread follows good land: the colony leans toward tiles with better temperature and water.");
            Milestone(0.01f, "1% of the planet is green", "A foothold. The edges of the colony are where it is most fragile, so watch them for die-back.");
            Milestone(0.05f, "5% coverage", "The colony is now big enough to change its own climate. Leaf colour and transpiration start to matter planet-wide.");
            Milestone(0.10f, "10% coverage", "A tenth of the planet. Growth gets harder as plants reach colder, drier land; adapt your traits for the conditions at the edge.");
            Milestone(0.20f, "20% coverage", "The planet is turning green. Keep an eye on CO2: plants lock carbon away, which slowly cools the world.");

            // --- decline
            if (s.Occupied > peakOccupied) peakOccupied = s.Occupied;
            if (peakOccupied >= 20 && s.Occupied < peakOccupied * 0.75f)
            {
                Remind("decline", Tone.Warning, "The colony is shrinking", $"{Diagnose(s, w)} {Recommend(s, w)}");
                peakOccupied = s.Occupied; // only warn again after a further drop
            }

            // --- DNA
            if (upgrades.Segments >= 1)
                SayOnce("first-dna", Tone.Info, "DNA earned",
                    $"You have a DNA segment to spend. Open Traits in the bottom-left. Lowering a trait costs 1 segment; raising one past the default costs 3+. {Recommend(s, w)}");
            if (upgrades.Segments >= 3)
                Remind("dna-banked", Tone.Info, $"{upgrades.Segments} DNA segments banked",
                    $"Unspent DNA does nothing for your plants. {Recommend(s, w)}");
            if (upgrades.Segments >= TraitsModel.MaxSegments)
                Remind("dna-full", Tone.Warning, "DNA is maxed out",
                    "You can't bank more segments, so new DNA is being wasted. Spend some in Traits.");

            // --- climate
            bool waterReady = w.RainMultiplier > 0f; // zero until the water system's first tick
            if (waterReady && !wasDrought && w.RainMultiplier < 0.8f)
            {
                wasDrought = true;
                Say(Tone.Warning, "Drought is setting in",
                    "Less rain is falling across the whole planet. Lower Transpiration keeps water in the soil; plants on high or sandy ground will suffer first.");
            }
            else if (wasDrought && w.RainMultiplier > 0.92f)
            {
                wasDrought = false;
                Say(Tone.Good, "The rains are back", "The drought has broken. A good time for the colony to push into drier land.");
            }

            if (s.MeanTemp > 32f)
                Remind("hot", Tone.Warning, "Your plants are overheating",
                    $"Average colony temperature is {s.MeanTemp:0} C. Paler leaves (higher Pigmentation) reflect sunlight, and more Transpiration cools tiles if there is water.");
            else if (s.MeanTemp < 12f)
                Remind("cold", Tone.Warning, "Your plants are cold",
                    $"Average colony temperature is {s.MeanTemp:0} C. Darker leaves (lower Pigmentation) absorb sunlight and warm the ground around them.");

            if (s.MeanWater < 0.2f)
                Remind("dry", Tone.Warning, "The colony is thirsty",
                    "Soil under your plants is drying out. Lower Transpiration so plants hold their water, or let Spread carry them toward basins and rivers.");

            if (w.IceCoverage > 0.3f)
                SayOnce("ice", Tone.Warning, "Ice is spreading",
                    "Ice reflects sunlight, which cools the planet and makes more ice. Dark-leaved plants (lower Pigmentation) push back against it.");

            if (s.MeanCo2 < 250f)
                SayOnce("co2", Tone.Info, "CO2 is running low",
                    $"Plants have pulled CO2 down to {s.MeanCo2:0} ppm. Less CO2 means less greenhouse warming, so expect the planet to cool.");

            lastOccupied = s.Occupied;
        }

        void Milestone(float coverage, string title, string body)
        {
            if (model.Stats.Coverage >= coverage) SayOnce("cov" + coverage, Tone.Good, title, body);
        }

        // ------------------------------------------------------------------ advice

        // Why the colony is struggling, from the colony-wide averages.
        static string Diagnose(PlantStats s, WaterStats w)
        {
            if (s.MeanTemp < 10f) return "It's too cold where your plants are.";
            if (s.MeanTemp > 35f) return "It's too hot where your plants are.";
            if (s.MeanWater < 0.15f) return "The soil under them is drying out.";
            if (w.RainMultiplier > 0f && w.RainMultiplier < 0.8f) return "The drought is starving them of rain.";
            return "Conditions at the edge of the colony are too harsh.";
        }

        // One concrete trait change to buy next, and whether it's affordable now.
        string Recommend(PlantStats s, WaterStats w)
        {
            PlantAttribute trait;
            int dir;
            string why;

            if (s.MeanTemp < 14f || w.IceCoverage > 0.3f) { trait = PlantAttribute.Pigmentation; dir = -1; why = "darker leaves warm a cold world"; }
            else if (s.MeanWater < 0.25f || (w.RainMultiplier > 0f && w.RainMultiplier < 0.8f)) { trait = PlantAttribute.Transpiration; dir = -1; why = "plants that sweat less survive dry spells"; }
            else if (s.MeanTemp > 30f) { trait = PlantAttribute.Pigmentation; dir = +1; why = "paler leaves reflect heat (and earn more DNA)"; }
            else if (s.Coverage < 0.05f && s.MeanSuitability > 0.55f) { trait = PlantAttribute.Spread; dir = +1; why = "conditions are good, so claim new land faster"; }
            else { trait = PlantAttribute.Canopy; dir = +1; why = "a bigger canopy grows faster and earns more DNA"; }

            TraitsModel upgrades = model.TraitUpgrades;
            int current = upgrades.Tiers[trait];
            int target = current + dir;
            if (target < 0 || target > TierTable.MaxTier)
                return $"Suggested: {trait} is already at its limit, so try Canopy or Spread instead.";

            int cost = upgrades.CostToMoveOnto(target);
            string action = $"{(dir > 0 ? "Raise" : "Lower")} {trait}";
            return upgrades.Segments >= cost
                ? $"Suggested: {action} now ({why}). You can afford it."
                : $"Suggested: {action} when you have {cost} segment{(cost == 1 ? "" : "s")} ({why}).";
        }

        // Explains which trait the player just changed.
        void OnTraitsChanged()
        {
            var tiers = model.TraitUpgrades.Tiers;
            for (int k = 0; k < tiers.Count; k++)
            {
                if (tiers[k] == knownTiers[k]) continue;
                bool up = tiers[k] > knownTiers[k];
                Say(Tone.Info, $"{(PlantAttribute)k} {(up ? "raised" : "lowered")} to tier {tiers[k]}", Effect((PlantAttribute)k, up));
                knownTiers[k] = tiers[k];
            }
        }

        static string Effect(PlantAttribute trait, bool up)
        {
            switch (trait)
            {
                case PlantAttribute.Canopy:
                    return up ? "Bigger canopy: faster growth and more DNA, and more shade keeps soil damp. It also strengthens the effect of leaf colour."
                              : "Smaller canopy: slower growth and less DNA, but leaf colour matters less.";
                case PlantAttribute.Transpiration:
                    return up ? "Plants sweat more: their tiles cool down, but soil dries faster. Best on hot, wet worlds."
                              : "Plants hold on to water: better through droughts, but they cool their surroundings less.";
                case PlantAttribute.Pigmentation:
                    return up ? "Paler leaves reflect sunlight, so the colony cools the planet. Paler plants also earn more DNA."
                              : "Darker leaves soak up sunlight, so the colony warms the planet. Good on cold worlds, but earns less DNA.";
                default:
                    return up ? "Seeds travel further: the colony expands faster, but each tile grows a little slower."
                              : "Seeds stay closer: slower expansion, but sturdier growth on each tile.";
            }
        }

        // ------------------------------------------------------------------ queue

        void SayOnce(string key, Tone tone, string title, string body)
        {
            if (!said.Add(key)) return;
            Say(tone, title, body);
        }

        void Remind(string key, Tone tone, string title, string body)
        {
            if (lastSaid.TryGetValue(key, out float t) && Time.unscaledTime - t < ReminderCooldown) return;
            lastSaid[key] = Time.unscaledTime;
            Say(tone, title, body);
        }

        void Say(Tone tone, string title, string body)
        {
            while (queue.Count >= MaxQueue) queue.Dequeue(); // stale tips make way for new ones
            queue.Enqueue(new Message { Title = title, Body = body, Tone = tone });
            AddLogEntry(tone, title, body); // the log keeps everything, even tips the popup queue drops
            Debug.Log($"[Advisor] {title}: {body}");
        }

        static Color ToneColor(Tone tone) =>
            tone == Tone.Good ? new Color(0.55f, 0.88f, 0.56f)
            : tone == Tone.Warning ? new Color(0.96f, 0.62f, 0.38f)
            : new Color(0.55f, 0.78f, 0.92f);

        void UpdateDisplay()
        {
            if (group == null) return;

            // Popups hidden: drop anything queued or on screen. Messages are still in the event log.
            if (!PopupsEnabled)
            {
                queue.Clear();
                showing = false;
                fadeStart = -1f;
                group.alpha = 0f;
                return;
            }

            float now = Time.unscaledTime;

            if (!showing && queue.Count > 0)
            {
                Message m = queue.Dequeue();
                titleText.text = m.Title;
                bodyText.text = m.Body;
                if (accent != null) accent.color = ToneColor(m.Tone);
                titleText.color = ToneColor(m.Tone);
                int words = m.Body.Split(' ').Length;
                showUntil = now + Mathf.Max(MinShowTime, words * SecondsPerWord);
                fadeStart = -1f;
                showing = true;
            }

            if (!showing) { group.alpha = 0f; return; }

            // Fade in, hold, fade out. A queued message shortens the hold so nothing waits too long.
            float holdEnd = queue.Count > 1 ? Mathf.Min(showUntil, now + 2f) : showUntil;
            if (now >= holdEnd && fadeStart < 0f) fadeStart = now;
            if (fadeStart >= 0f)
            {
                group.alpha = 1f - (now - fadeStart) / FadeTime;
                if (group.alpha <= 0f) { showing = false; group.alpha = 0f; }
            }
            else group.alpha = Mathf.MoveTowards(group.alpha, 1f, Time.unscaledDeltaTime / FadeTime);
        }

        // ------------------------------------------------------------------ event log

        // Adds one line: the world clock time, then the message title. Follows the newest line unless the player has scrolled up.
        void AddLogEntry(Tone tone, string title, string body)
        {
            if (logText == null) return;

            // read where the player is scrolled to before the text grows
            float overflow = logText.rectTransform.rect.height - logScroll.viewport.rect.height;
            bool following = overflow <= 1f || logScroll.verticalNormalizedPosition * overflow <= LogFollowDistance;

            string stamp = WorldClock.Current != null ? WorldClock.Current.TimeString : "--:--:--";
            string line = $"<color=#{ColorUtility.ToHtmlStringRGB(StampColor)}>{stamp}</color>  " +
                $"<color=#{ColorUtility.ToHtmlStringRGB(ToneColor(tone))}>{title}</color>";
            if (includeDetailsInLog)
                line += $"\n<color=#{ColorUtility.ToHtmlStringRGB(StampColor)}>{body}</color>";

            logLines.Add(line);
            if (logLines.Count > MaxLogEntries) logLines.RemoveAt(0);
            logText.text = string.Join("\n", logLines);

            if (following) scrollPending = true; // LateUpdate scrolls down once the layout has resized
        }

        // ------------------------------------------------------------------ UI

        void BuildPanel()
        {
            var canvas = GetComponent<Canvas>();
            if (canvas == null)
            {
                canvas = gameObject.AddComponent<Canvas>();
                var newScaler = gameObject.AddComponent<CanvasScaler>();
                newScaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                newScaler.referenceResolution = new Vector2(1920f, 1080f);
                newScaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
                gameObject.AddComponent<GraphicRaycaster>();
            }

            // Enforced even for a prefab's own canvas: overlay mode draws after every camera,
            // and the sort order decides the stacking against other overlay canvases.
            canvas.renderMode = RenderMode.WorldSpace;
            //canvas.overrideSorting = true; // also covers the case where this canvas ends up nested under another
            canvas.sortingOrder = sortingOrder;

            // find the popup pieces by name unless they were assigned in the inspector
            if (panel == null) panel = FindChild<Image>(transform, "Advisor Panel");
            if (panel != null)
            {
                if (accent == null) accent = FindChild<Image>(panel.transform, "Accent");
                if (titleText == null) titleText = FindChild<TMP_Text>(panel.transform, "Title");
                if (bodyText == null) bodyText = FindChild<TMP_Text>(panel.transform, "Text");
            }
            if (panel == null || titleText == null || bodyText == null)
            {
                if (panel != null) Debug.LogWarning("[Advisor] Advisor Panel is missing a Title or Text child. Building the default popup instead.", this);
                BuildDefaultPopup();
            }

            // the popup only fades in and out, so it must never catch clicks meant for the world
            panel.raycastTarget = false;
            if (accent != null) accent.raycastTarget = false;
            titleText.raycastTarget = false;
            bodyText.raycastTarget = false;

            group = panel.GetComponent<CanvasGroup>();
            if (group == null) group = panel.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;

            BuildLog();
        }

        // Finds a named child of a given component type, including inactive ones.
        static T FindChild<T>(Transform root, string childName) where T : Component
        {
            foreach (T c in root.GetComponentsInChildren<T>(true))
                if (c.name == childName && c.transform != root) return c;
            return null;
        }

        // Fallback when the prefab hierarchy isn't there. Layout comes from the Popup (fallback only) fields.
        void BuildDefaultPopup()
        {
            if (panel != null) Destroy(panel.gameObject);

            panel = new GameObject("Advisor Panel", typeof(Image)).GetComponent<Image>();
            panel.color = new Color(0.055f, 0.105f, 0.105f, 0.94f);
            RectTransform rect = panel.rectTransform;
            rect.SetParent(transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);
            rect.anchoredPosition = popupPosition;
            rect.sizeDelta = popupSize;

            accent = new GameObject("Accent", typeof(Image)).GetComponent<Image>();
            accent.transform.SetParent(rect, false);
            RectTransform a = accent.rectTransform;
            a.anchorMin = new Vector2(0f, 0f);
            a.anchorMax = new Vector2(0f, 1f);
            a.pivot = new Vector2(0f, 0.5f);
            a.sizeDelta = new Vector2(6f, 0f);
            a.anchoredPosition = Vector2.zero;

            float titleHeight = titleFontSize * 1.5f;
            titleText = AddLabel(rect, titleFontSize, new Vector2(22f, -(titleHeight + 12f)), new Vector2(-16f, -12f));
            titleText.name = "Title";
            titleText.rectTransform.anchorMin = new Vector2(0f, 1f); // top strip only
            titleText.fontStyle = FontStyles.Bold;
            titleText.alignment = TextAlignmentOptions.TopLeft;

            bodyText = AddLabel(rect, bodyFontSize, new Vector2(22f, 12f), new Vector2(-16f, -(titleHeight + 14f)));
            bodyText.name = "Text";
            bodyText.alignment = TextAlignmentOptions.TopLeft;
            bodyText.enableAutoSizing = true;
            bodyText.fontSizeMin = bodyFontMin;
            bodyText.fontSizeMax = bodyFontSize;
        }

        // Finds a panel named EventLogPanel in this scene, so it works with the auto-created advisor too
        RectTransform FindLogContainer()
        {
            foreach (RectTransform r in FindObjectsByType<RectTransform>(FindObjectsInactive.Include))
                if (r.name == LogContainerName && r.gameObject.scene == gameObject.scene) return r;
            return null;
        }

        // Scrollable event log. Mouse wheel, dragging, or the scrollbar all scroll it.
        // Builds inside logContainer / EventLogPanel when one exists, otherwise in the bottom-right corner.
        void BuildLog()
        {
            RectTransform host = logContainer != null ? logContainer : FindLogContainer();
            bool inHost = host != null;

            var root = new GameObject("Event Log", typeof(RectTransform), typeof(ScrollRect));
            RectTransform rect = (RectTransform)root.transform;
            float top; // space reserved above the text

            if (inHost)
            {
                // fill the provided panel. Its own background and sprite stay as they are
                rect.SetParent(host, false);
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = Vector2.zero;
                rect.offsetMax = Vector2.zero;
                root.AddComponent<LayoutElement>().ignoreLayout = true; // a Layout Group on the panel won't move it
                top = 10f;
            }
            else
            {
                rect.SetParent(transform, false);
                root.AddComponent<Image>().color = new Color(0.055f, 0.105f, 0.105f, 0.94f);
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0f);
                rect.anchoredPosition = new Vector2(-24f, 24f);
                rect.sizeDelta = new Vector2(540f, 300f);
                top = 40f;

                // header strip along the top
                TMP_Text header = AddLabel(rect, 22f, Vector2.zero, Vector2.zero);
                RectTransform h = header.rectTransform;
                h.anchorMin = new Vector2(0f, 1f);
                h.anchorMax = Vector2.one;
                h.offsetMin = new Vector2(14f, -36f);
                h.offsetMax = new Vector2(-14f, -6f);
                header.text = "Event log";
                header.fontStyle = FontStyles.Bold;
                header.color = StampColor;
                header.alignment = TextAlignmentOptions.MidlineLeft;
            }

            // the viewport clips the text. Its clear image is what catches the mouse wheel and drags
            Image viewImage = new GameObject("Log Viewport", typeof(Image), typeof(RectMask2D)).GetComponent<Image>();
            viewImage.transform.SetParent(rect, false);
            viewImage.color = Color.clear;
            RectTransform viewport = viewImage.rectTransform;
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(14f, 10f);
            viewport.offsetMax = new Vector2(-24f, -top);

            // one text object holds every line. It grows downward as lines are added
            logText = new GameObject("Log Text", typeof(TextMeshProUGUI), typeof(ContentSizeFitter)).GetComponent<TextMeshProUGUI>();
            logText.transform.SetParent(viewport, false);
            logText.fontSize = logFontSize;
            logText.alignment = TextAlignmentOptions.TopLeft;
            logText.paragraphSpacing = 8f;
            logText.raycastTarget = false;
            logText.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            RectTransform content = logText.rectTransform;
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = Vector2.zero;

            // slim scrollbar on the right edge. The ScrollRect sizes the handle
            Image track = new GameObject("Log Scrollbar", typeof(Image), typeof(Scrollbar)).GetComponent<Image>();
            track.transform.SetParent(rect, false);
            track.color = new Color(1f, 1f, 1f, 0.08f);
            RectTransform t = track.rectTransform;
            t.anchorMin = new Vector2(1f, 0f);
            t.anchorMax = Vector2.one;
            t.pivot = new Vector2(1f, 0.5f);
            t.offsetMin = new Vector2(-18f, 10f);
            t.offsetMax = new Vector2(-8f, -top);

            Image handle = new GameObject("Handle", typeof(Image)).GetComponent<Image>();
            handle.transform.SetParent(t, false);
            handle.color = new Color(1f, 1f, 1f, 0.35f);
            handle.rectTransform.anchorMin = Vector2.zero;
            handle.rectTransform.anchorMax = Vector2.one;
            handle.rectTransform.offsetMin = Vector2.zero;
            handle.rectTransform.offsetMax = Vector2.zero;

            var bar = track.GetComponent<Scrollbar>();
            bar.handleRect = handle.rectTransform;
            bar.targetGraphic = handle;
            bar.direction = Scrollbar.Direction.BottomToTop;

            logScroll = root.GetComponent<ScrollRect>();
            logScroll.viewport = viewport;
            logScroll.content = content;
            logScroll.horizontal = false;
            logScroll.vertical = true;
            logScroll.movementType = ScrollRect.MovementType.Clamped;
            logScroll.scrollSensitivity = 30f;
            logScroll.verticalScrollbar = bar;
            logScroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
        }

        // Label stretched over the parent with the given edge offsets (min = left/bottom, max = right/top).
        static TMP_Text AddLabel(RectTransform parent, float size, Vector2 min, Vector2 max)
        {
            var label = new GameObject("Text", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(parent, false);
            label.fontSize = size;
            label.raycastTarget = false;
            RectTransform r = label.rectTransform;
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.offsetMin = min;
            r.offsetMax = max;
            return label;
        }
    }
}