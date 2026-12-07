using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

namespace WorldSim
{
    // The guide starts with lessons on reading the map, planting, and traits.
    // After the last question it stays available as a live guide for the rest of the run.
    // The world runs the simulation. This script reads its state and tells the player what to try.
    public sealed class GameplayTutorial : MonoBehaviour
    {
        const string PrefabPath = "FieldGuide"; // Assets/Resources/FieldGuide.prefab

        const int GrowthUpdates = 6;          // growth updates to watch after planting
        const int ExperimentUpdates = 12;    // growth updates before saving the after reading
        const float RefreshInterval = 0.2f;  // seconds between refreshing the guide text

        // The two sites in the "Where would you plant?" lesson.
        // The readings text and the map search both use these, so they always agree
        const float SiteATemp = 19f, SiteAWater = 0.45f;
        const float SiteBTemp = 23f, SiteBWater = 0.92f;
        const float TempTolerance = 1f;      // a 1 °C miss counts the same as a 0.1 water miss when picking the closest block
        const float WaterTolerance = 0.1f;
        const int SiteSize = 5;              // each site outline covers SiteSize x SiteSize tiles (keep this odd)
        const int SiteRadius = SiteSize / 2;
        const int SiteSpacing = 8;           // minimum tiles between the two site centers
        const float MarkerThickness = 4f;    // outline width in canvas units
        const float MarkerPulseSeconds = 1.6f; // one full red, black, red cycle
        static readonly Color MarkerColor = Color.red;

        // Call-to-action arrows. Each step lists the UI objects to point at, by name. The first one that is visible wins
        static readonly CallToAction.Step TempFilterStep = new CallToAction.Step(CallToAction.Side.Auto, "TempFilterButton", "Show/Hide");
        static readonly CallToAction.Step WaterFilterStep = new CallToAction.Step(CallToAction.Side.Auto, "WaterFilterButton", "Show/Hide");
        static readonly CallToAction.Step AlbedoFilterStep = new CallToAction.Step(CallToAction.Side.Auto, "AlbedoFilterButton", "Show/Hide");
        static readonly CallToAction.Step TickStep = new CallToAction.Step(CallToAction.Side.Below, "Tick scroll bar");
        static readonly CallToAction.Step TraitsStep = new CallToAction.Step(CallToAction.Side.Auto, "TraitsButton");

        // stores for lesson order and holds it for the lesson number display
        enum Lesson { Survey, ChooseSite, Seed, Growth, Dna, Tradeoff, Monitor }

        // each filter gets its own flag so the survey can remember more than one at a time
        [System.Flags]
        enum Surveyed { None = 0, Temperature = 1, Water = 2, Albedo = 4, All = Temperature | Water | Albedo }

        // Only used when the prefab is missing and the panel is built in code
        static readonly Color Surface = new Color(0.045f, 0.09f, 0.095f, 0.98f);
        static readonly Color Accent = new Color(0.66f, 0.91f, 0.75f);
        static readonly Color Muted = new Color(0.73f, 0.82f, 0.82f);
        static readonly Color Primary = new Color(0.17f, 0.36f, 0.29f);
        static readonly Color Secondary = new Color(0.16f, 0.24f, 0.26f);

        // UI references. Assign these on the FieldGuide prefab.
        // showButton must sit outside panel, directly under the root canvas, so it stays visible when the panel hides
        [Header("UI (assign on the FieldGuide prefab)")]
        [SerializeField] RectTransform panel;
        [SerializeField] Canvas guideCanvas;
        [SerializeField] TMP_Text title, progress, explanation, legend, readings, instruction;
        [SerializeField] Button firstButton, secondButton, hideButton, showButton;

        [Header("Site outlines")]
        [SerializeField] bool flipMapRows; // turn on if the A/B outlines appear upside down compared to the map

        // whole lotta declarations
        PlantPlacer planter;
        PlantModel model;
        TickEngine ticks;
        EndGameSystem endGame;
        TraitsMenu traitsMenu;
        float coverageGoal;

        Lesson lesson;
        Surveyed surveyed;     // all filters the player has opened in this run
        Surveyed activeFilter; // the one on screen right now
        string answerFeedback;
        bool answered;
        int growthStartTick;
        float startingSpeed;
        bool startingPaused;
        bool usedTimeControls;
        readonly int[] lastTiers = new int[4]; // previous tier for each trait, in PlantAttribute order for explaining consequence an impact

        // experiments compare the last tier change to current world
        string experimentTitle;
        string experimentPrediction;
        PlantStats beforeChange;
        PlantStats? afterChange;
        int changeTick;
        bool showExperiment;

        // Site A/B outlines on the map for the choose-a-site lesson
        Tilemap tilemap;
        Vector2Int tileOrigin;       // cell of the grid's tile 0, taken from the tilemap bounds
        int gridHeight;
        Vector2Int siteA, siteB;     // center tile of each site block
        bool sitesSearched, sitesValid;
        RectTransform markerRoot, markerA, markerB;
        Graphic[] markerGraphics;    // every edge and letter, so the pulse can recolor them together

        // Call-to-action arrow
        CallToAction callToAction;
        bool openedTraits;           // set once the player opens Traits during the DNA lesson

        string firstOption, secondOption;
        bool collapsed;
        float nextRefresh;

        // function called by bootstrapper 
        public static void TryStart(WorldBootstrap world, float victoryCoverage)
        {
            if (!world.TryGetComponent(out PlantPlacer planter) || !planter.isActiveAndEnabled)
                return;

            GameplayTutorial guide;
            GameplayTutorial prefab = Resources.Load<GameplayTutorial>(PrefabPath);
            if (prefab != null)
            {
                guide = Instantiate(prefab);
                guide.name = "Field Guide";
                SceneManager.MoveGameObjectToScene(guide.gameObject, world.gameObject.scene);
            }
            else
            {
                // Fallback: the old code-built panel
                Debug.LogWarning("GameplayTutorial: FieldGuide prefab not found in Resources, building default panel.");
                var overlay = new GameObject("Field Guide", typeof(RectTransform),
                    typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
                SceneManager.MoveGameObjectToScene(overlay, world.gameObject.scene);
                guide = overlay.AddComponent<GameplayTutorial>();
            }

            guide.planter = planter;
            guide.model = world.Model;
            guide.ticks = world.GetComponent<TickEngine>();
            guide.endGame = world.EndGame;
            guide.coverageGoal = Mathf.Clamp01(victoryCoverage);

            // The menu can start hidden
            foreach (var menu in FindObjectsByType<TraitsMenu>(FindObjectsInactive.Include))
            {
                if (menu.gameObject.scene != guide.gameObject.scene) continue;
                guide.traitsMenu = menu;
                break;
            }

            // store the starting tiers so it can make recs based off what tiers you currently have
            for (int i = 0; i < guide.lastTiers.Length; i++)
                guide.lastTiers[i] = guide.model.TraitUpgrades.Tiers[i];

            guide.model.TraitUpgrades.Changed += guide.OnTraitChanged;
            FieldViewToggle.FilterToggled += guide.OnFilterToggled;

            if (guide.panel != null) guide.WirePrefab(); // prefab path: references were assigned in the Inspector
            else guide.BuildPanel();                     // fallback path

            guide.callToAction = CallToAction.Create(guide.guideCanvas);
            guide.ShowLesson(Lesson.Survey);
        }

        // if scene is closed get rid of cached info and reset it
        void OnDestroy()
        {
            FieldViewToggle.FilterToggled -= OnFilterToggled;
            if (model != null) model.TraitUpgrades.Changed -= OnTraitChanged;
        }

        // keeps track of which filters are on and if you have enabled a certain one
        void OnFilterToggled(FieldViewToggle filter, bool isOn)
        {
            if (filter.gameObject.scene != gameObject.scene) return;

            activeFilter = isOn ? filter.AlternateFieldName switch
            {
                "temperature" => Surveyed.Temperature,
                "water" => Surveyed.Water,
                "albedo" => Surveyed.Albedo,
                _ => Surveyed.None
            } : Surveyed.None;

            surveyed |= activeFilter; // closing a filter keeps it marked as seen
            nextRefresh = 0f; // update the tooltip on next frame to mark
        }

        // saves the previous colony status before the trait has time to impact it for comparison
        void OnTraitChanged()
        {
            for (int i = 0; i < lastTiers.Length; i++)
            {
                int tier = model.TraitUpgrades.Tiers[i];
                int previous = lastTiers[i];
                if (previous == tier) continue;

                // each trait change will trigger this
                lastTiers[i] = tier;
                var trait = (PlantAttribute)i;
                experimentTitle = $"{trait} tier {previous} to {tier}";
                experimentPrediction = ExplainTrait(trait, tier > previous);
                beforeChange = model.Stats;
                afterChange = null;
                changeTick = ticks.TickNumber;
                showExperiment = true;
            }
        }

        // checks for other player actions post traditional updates
        void LateUpdate()
        {
            // growth lesson when they plant a seed
            if (lesson == Lesson.Seed && planter.LastPlantedTile.HasValue)
                ShowLesson(Lesson.Growth);

            // speed up/pause lesson
            if (lesson == Lesson.Growth && !usedTimeControls)
                usedTimeControls = ticks.Paused != startingPaused
                    || !Mathf.Approximately(ticks.GetTickRate(), startingSpeed);

            // save final status
            if (experimentTitle != null && !afterChange.HasValue)
            {
                int elapsed = UpdatesSince(changeTick);
                if (elapsed >= ExperimentUpdates || (elapsed > 0 && model.Stats.Occupied == 0))
                    afterChange = model.Stats;
            }

            // opening Traits during the DNA lesson completes its arrow
            if (lesson == Lesson.Dna && traitsMenu != null && traitsMenu.IsOpen) openedTraits = true;

            // runs every frame so the outlines stay on their tiles when the camera moves
            UpdateSiteMarkers();
            UpdateCallToAction();

            bool wasVisible = guideCanvas.enabled;
            guideCanvas.enabled = traitsMenu == null || !traitsMenu.IsOpen;
            if (collapsed || !guideCanvas.enabled || (wasVisible && Time.unscaledTime < nextRefresh)) return;
            Refresh();
        }

        int UpdatesSince(int startTick)
        {
            int interval = ticks.SlowGroupInterval;
            // just some nonsense cause ticks are weird 
            return (ticks.TickNumber + interval - 1) / interval - (startTick + interval - 1) / interval;
        }

        void ShowLesson(Lesson next)
        {
            lesson = next;
            answered = false;
            answerFeedback = null;
            openedTraits = false;
            // used to detect speed up/slowdown lesson completion
            if (next == Lesson.Growth)
            {
                growthStartTick = ticks.TickNumber;
                startingSpeed = ticks.GetTickRate();
                startingPaused = ticks.Paused;
                usedTimeControls = false;
            }
            Refresh();
        }

        // EDIT LESSON TEXT BELOW
        void Refresh()
        {
            // even when paused it can still update because real time
            nextRefresh = Time.unscaledTime + RefreshInterval;

            // the lesson counter is hidden entirely once the lessons are done
            progress.gameObject.SetActive(lesson != Lesson.Monitor);
            if (lesson != Lesson.Monitor) progress.text = $"{(int)lesson + 1} / {(int)Lesson.Monitor}";

            legend.text = activeFilter switch
            {
                Surveyed.Temperature => "Temperature   |   Blue-purple = cold   •   Green = mild   •   Red = hot",
                Surveyed.Water => "Soil water   |   Red = dry   •   Green = moist   •   Blue = very wet",
                Surveyed.Albedo => "Albedo   |   Dark = absorbs more light   •   Green = in between   •   White = reflects more",
                _ => "Plant map   |   Darker plants = more plant material   •   Blue = open water   •   White = ice"
            };
            // not every lesson uses all buttons so hides for now
            firstOption = secondOption = null;

            switch (lesson)
            {
                case Lesson.Survey:
                    ShowSurvey();
                    break;
                case Lesson.ChooseSite:
                    ShowQuestion("Where would you plant?",
                        "Both sites have mild temperatures. Light, humidity, and CO2 are the same. Which site would you try first?",
                        $"Site A   {SiteATemp:0} °C, water {SiteAWater:0.00}\nSite B   {SiteBTemp:0} °C, water {SiteBWater:0.00}",
                        "Plant at Site A", "Plant at Site B");
                    break;
                case Lesson.Seed:
                    SetCopy("Plant your first seed",
                        "Suitability tells you how well plants can grow here. It combines temperature, soil water, light, humidity, and CO2.",
                        ReadMap("Point at a tile to see what conditions are like there."),
                        "Point at a tile near the middle of the map. If it says Suitable now, click to plant.");
                    break;
                case Lesson.Growth:
                    ShowGrowth();
                    break;
                case Lesson.Dna:
                    ShowDna();
                    break;
                case Lesson.Tradeoff:
                    ShowQuestion("What would you change?",
                        "The soil is drying out, and your colony is already close to being too cold. Which change would you try first?",
                        "Think about what each trait would do to both water and temperature.",
                        "Raise Pigmentation", "Lower Transpiration");
                    break;
                case Lesson.Monitor:
                    ShowMonitor();
                    break;
            }
            SetButton(firstButton, firstOption);
            SetButton(secondButton, secondOption);
        }

        void ShowSurvey()
        {
            string explanation = activeFilter switch
            {
                Surveyed.Temperature => "Seedlings can struggle in both heat and cold. Find a mild spot, then see how much water the soil holds there.",
                Surveyed.Water => "Rain adds water, runoff moves it, and evaporation sends it back into the air. Roots can struggle in soil that's too dry or soaked.",
                Surveyed.Albedo => "Albedo is how much sunlight a surface reflects. Reflecting more can cool the ground and leave plants with less light for photosynthesis.",
                _ => "Let's find a good spot for your first seed. Each map filter gives you a clue about where it could grow."
            };
            bool ready = surveyed == Surveyed.All && activeFilter == Surveyed.None;
            string task = ready ? "You've tried all three filters. Which conditions would give your seed a good start?"
                : "Start with Temperature, then try Water and Albedo. Click the active filter again to return to the plant map.";
            string journal = $"{SurveyStatus(Surveyed.Temperature, "Temperature")}   •   " +
                $"{SurveyStatus(Surveyed.Water, "Water")}   •   {SurveyStatus(Surveyed.Albedo, "Albedo")}";
            SetCopy("Get to know your planet", explanation, ReadMap(journal), task);
            if (ready) firstOption = "Make a prediction";
        }

        // marks filters as read if been enabled
        string SurveyStatus(Surveyed field, string name) =>
            (surveyed & field) != 0 ? $"{name} seen" : name;

        // reads the tile the player is hovering over so they can see it easily in lesson panel
        string ReadMap(string fallback)
        {
            if (!planter.TryReadPointerTile(out int tile)) return fallback;

            WorldGrid grid = ticks.Grid;
            float temperature = grid.GetField("temperature")[tile];
            float water = grid.GetField("water")[tile];
            float albedo = grid.GetField("albedo")[tile];
            float suitability = grid.GetField("suitability")[tile];
            string values = $"Tile {tile % grid.Width}, {tile / grid.Width}   •   {temperature:0.0} °C   •   Soil water {water:0.00}   •   Albedo {albedo:0%}";
            if (lesson != Lesson.Seed) return $"{fallback}\n{values}";
            if (ticks.TickNumber == 0) return $"{values}\nPress Play to see how suitable this tile is.";

            string outcome = model.CanGrowAt(suitability) ? "Suitable now" : "Too harsh now";
            return $"{values}\nSuitability {suitability:0.00}   •   {outcome}";
        }

        // both options persist until correct answer is given
        void ShowQuestion(string heading, string question, string context, string first, string second)
        {
            SetCopy(heading, question, context, answerFeedback ?? "Pick the answer you'd try in your own run.");
            // the first button turns into continue once the player gets it right
            firstOption = answered ? "Continue" : first;
            if (!answered) secondOption = second;
        }

        // shows how much the first plant has grown and how far the colony has spread
        void ShowGrowth()
        {
            int elapsed = UpdatesSince(growthStartTick);
            PlantStats stats = model.Stats;
            int seed = planter.LastPlantedTile.Value;
            float biomass = ticks.Grid.GetField("biomass")[seed];
            // wait for a growth update before counting zero occupied tiles as a loss
            bool colonyLost = elapsed > 0 && stats.Occupied == 0;
            // the player can keep going through the guide even if the colony dies out
            bool ready = colonyLost || (usedTimeControls && elapsed >= GrowthUpdates);
            // tell the player what still needs to happen before they can move on
            string task = colonyLost ? "Your seed didn't make it. You can try a different spot or keep going to see how traits help plants survive."
                : ready ? ColonyTip(stats, 1)
                : !usedTimeControls ? "Try the Speed slider or Play / Pause. Watch the first tile and see when nearby tiles start to fill."
                : ticks.Paused ? "Press Play to give your plants time to grow."
                : $"See what changes as the colony grows ({Mathf.Min(elapsed, GrowthUpdates)}/{GrowthUpdates} updates).";

            SetCopy("Watch growth and spread",
                "Plants use CO2 from the air to build biomass, or plant material. Coverage tells you how much of the planet has plants.",
                $"Biomass on your first tile {model.Growth.BSeed:0.0%} at planting, {biomass:0.0%} now\nTiles with plants {stats.Occupied:N0}   •   Planet coverage {stats.Coverage:0.000%}",
                task);
            if (ready) firstOption = "Learn about DNA";
        }

        // shows how living plants earn dna as time runs and how to spend it on traits
        void ShowDna()
        {
            SetCopy("Earn and spend DNA",
                "Your plants earn DNA while time runs. When the meter fills, you get a segment to spend. More leaf area and higher Pigmentation fill it faster.",
                DnaStatus(),
                "Check the cost beside + or - in Traits. Either button spends DNA to move a trait one level.");
            firstOption = "Continue";
        }

        // shows how many dna segments are ready to spend and how close the next one is
        string DnaStatus()
        {
            // reads from the same model as the traits menu so the numbers match
            TraitsModel dna = model.TraitUpgrades;
            string progressText = dna.Segments >= TraitsModel.MaxSegments
                ? "Bank full" : $"Next segment {dna.SegmentProgress:0.0%}";
            return $"DNA {dna.Segments}/{TraitsModel.MaxSegments} banked   •   {progressText}";
        }

        // after the lessons the player can switch between the live colony and the last experiment
        void ShowMonitor()
        {
            PlantStats stats = model.Stats;
            // only tiles with plants count toward these averages
            string climate = stats.Occupied > 0
                ? $"Colony {stats.MeanTemp:0.0} °C   •   Soil water {stats.MeanWater:0.00}   •   Suitability {stats.MeanSuitability:0.00}"
                : "No plants are growing yet. Find a suitable tile and plant a seed.";
            string status = $"Coverage {stats.Coverage:0.00%} / {coverageGoal:0.##%}   •   {DnaStatus()}";
            if (showExperiment && experimentTitle != null)
            {
                // shows live readings during the experiment and keeps the final result once it ends
                PlantStats sample = afterChange ?? stats;
                string data = $"Tiles with plants {beforeChange.Occupied:N0} to {sample.Occupied:N0}";
                // only compare temperature and water if there were plants in both readings
                if (beforeChange.Occupied > 0 && sample.Occupied > 0)
                    data += $"   •   {beforeChange.MeanTemp:0.0} to {sample.MeanTemp:0.0} °C   •   Soil water {beforeChange.MeanWater:0.00} to {sample.MeanWater:0.00}";
                // the saved result stays put while the advice keeps using the live colony
                string task = afterChange.HasValue ? ColonyTip(stats, sample.Occupied == 0 ? null : beforeChange.Occupied)
                    : ticks.Paused ? "Press Play to see how your colony responds to the new trait."
                    : $"Watch what changes after your trait choice ({UpdatesSince(changeTick)}/{ExperimentUpdates} updates).";
                SetCopy(experimentTitle, experimentPrediction, $"{data}\n{status}", task);
            }
            else
            {
                // uses the game's win settings dynamically so the guide shows the same targets and isnt hardcoded
                string conditions = $"To win, cover at least {coverageGoal:0.##%} of the planet and keep the colony's average temperature " +
                    $"between {endGame.VictoryMinTemperature:0.#} and {endGame.VictoryMaxTemperature:0.#} °C " +
                    $"for {endGame.VictoryHoldUpdates} consecutive growth updates.";
                string hold = endGame.KeptPlaying ? "Free play" : $"Victory hold {endGame.VictoryProgress:0%}";
                SetCopy("Grow a stable colony", conditions, $"{status}   •   {hold}\n{climate}", MonitorTip(stats));
            }

            // only show actions for the menu and experiment when they are available
            if (traitsMenu != null) firstOption = "Open Traits";
            if (experimentTitle != null) secondOption = showExperiment ? "Show colony" : "Last experiment";
        }

        // explains why the victory timer reset before giving general colony advice
        string MonitorTip(PlantStats stats)
        {
            if (stats.Occupied > 0 && !endGame.KeptPlaying && endGame.LastReset != EndGameSystem.ProgressReset.None)
            {
                return endGame.LastReset switch
                {
                    EndGameSystem.ProgressReset.LowCoverage => "The timer reset when coverage dropped. Use the filters to see what's changing at the edge of your colony.",
                    EndGameSystem.ProgressReset.TooCold => "The timer reset because your colony got too cold. Darker leaves absorb more sunlight. Check Temperature after a change.",
                    _ => "The timer reset because your colony got too hot. Paler leaves reflect more sunlight. Check Temperature after a change."
                };
            }

            return ColonyTip(stats);
        }

        // gives one tip at a time, starting with survival and climate before looking at spread
        string ColonyTip(PlantStats stats, int? occupiedBefore = null)
        {
            if (stats.Occupied == 0)
                return "You can plant again. Look for mild temperatures and moist soil, then point at a tile to check its suitability.";

            // checks soil water against what plants prefer and temperature against the win range
            FactorCurve water = model.Growth.WaterFactor;
            bool hot = stats.MeanTemp > endGame.VictoryMaxTemperature;
            // when it is hot and dry, suggest cooling that does not use more soil water
            if (hot && stats.MeanWater < water.OptLo)
                return "Your colony is hot and dry. Try raising Pigmentation so paler leaves reflect more sunlight. Raising Transpiration would use more water.";
            if (stats.MeanWater < water.OptLo)
                return $"Soil water is {stats.MeanWater:0.00}. Your plants prefer at least {water.OptLo:0.00}. Try lowering Transpiration to save water, then keep an eye on heat.";
            if (stats.MeanWater > water.OptHi)
                return $"Soil water is {stats.MeanWater:0.00}. Your plants prefer {water.OptHi:0.00} or less. Open Water and look for green tiles near the blue patches.";
            if (hot)
                return $"Your colony is above {endGame.VictoryMaxTemperature:0.#} °C. Try raising Pigmentation so paler leaves reflect more sunlight.";
            if (stats.MeanTemp < endGame.VictoryMinTemperature)
                return $"Your colony is below {endGame.VictoryMinTemperature:0.#} °C. Try lowering Pigmentation so darker leaves absorb more sunlight.";
            // look at the colony's edges if it lost tiles or the ground is too harsh for growth
            if ((occupiedBefore.HasValue && stats.Occupied < occupiedBefore.Value) || !model.CanGrowAt(stats.MeanSuitability))
                return "Check the edge of your colony with Temperature and Water. The average can look fine even when some tiles are struggling.";
            if (occupiedBefore.HasValue && stats.Occupied > occupiedBefore.Value)
                return $"Your plants have reached {stats.Occupied - occupiedBefore.Value:N0} more tiles. Give your current traits time to work and see if coverage keeps growing.";
            // once the climate looks good, help the player work toward the coverage goal
            if (stats.Coverage < coverageGoal)
                return "Check the empty tiles next to your plants. If they're suitable, raising Spread can help you reach them faster, but it'll slow growth on tiles you already have.";

            return "Your coverage and temperature are on target. Keep time running and watch for any change in temperature.";
        }

        // edit trait explanations here
        // these tell the player what raising or lowering the trait is expected to do
        static string ExplainTrait(PlantAttribute trait, bool raised) => trait switch
        {
            PlantAttribute.Canopy => raised
                ? "More leaf area helps plants grow and earn DNA faster. It also uses more water."
                : "Less leaf area saves water. Your plants grow more slowly and earn less DNA.",
            PlantAttribute.Transpiration => raised
                ? "More water escapes through leaves. That can cool the plants, but it also dries out the soil faster."
                : "Less water escapes through leaves, so more stays in the soil. Your plants also lose some of that cooling.",
            PlantAttribute.Pigmentation => raised
                ? "Paler leaves reflect more sunlight, raising albedo. That can cool the surface but leave plants with less light for photosynthesis."
                : "Darker leaves absorb more sunlight. That can warm the surface and give plants more light for photosynthesis.",
            _ => raised
                ? "Your plants spread to nearby suitable tiles faster, but each plant takes longer to grow."
                : "Your plants grow faster where they already are, but take longer to spread to new tiles."
        };

        // the first button can pick an answer, advance a lesson, or open traits
        void SelectFirst()
        {
            switch (lesson)
            {
                case Lesson.Survey: ShowLesson(Lesson.ChooseSite); break;
                case Lesson.ChooseSite:
                    if (answered) ShowLesson(Lesson.Seed);
                    else Answer(true, "Site A is a good bet. Both sites are mild, but A has moist soil and B is close to being waterlogged.");
                    break;
                case Lesson.Growth: ShowLesson(Lesson.Dna); break;
                case Lesson.Dna: ShowLesson(Lesson.Tradeoff); break;
                case Lesson.Tradeoff:
                    if (answered) ShowLesson(Lesson.Monitor);
                    else Answer(false, "Paler leaves reflect more sunlight, so they could make the colony colder. Which change would save water and reduce cooling?");
                    break;
                case Lesson.Monitor: traitsMenu.Open(); break;
            }
        }

        // the second button can pick an answer or switch the live guide view
        void SelectSecond()
        {
            switch (lesson)
            {
                case Lesson.ChooseSite:
                    Answer(false, "The temperature at Site B looks good. Check its water reading too. Soil that's almost soaked can be hard on roots.");
                    break;
                case Lesson.Tradeoff:
                    Answer(true, "Lower Transpiration keeps water in the soil and reduces cooling. If you try it, watch both readings to see what changes.");
                    break;
                case Lesson.Monitor:
                    showExperiment = !showExperiment;
                    Refresh();
                    break;
            }
        }

        // shows feedback as soon as the player picks an answer
        void Answer(bool correct, string feedback)
        {
            answered = correct;
            answerFeedback = feedback;
            Refresh();
        }

        // updates the title, explanation, readings, and next step for the current screen
        void SetCopy(string heading, string body, string evidence, string task)
        {
            title.text = heading;
            explanation.text = body;
            readings.text = evidence;
            instruction.text = task;
        }

        // hides the panel and leaves a button to reopen it at the same lesson
        void SetCollapsed(bool hide)
        {
            collapsed = hide;
            panel.gameObject.SetActive(!hide);
            showButton.gameObject.SetActive(hide);
            if (!hide) Refresh();
        }

        // ---------- Call-to-action arrows ----------

        // Which UI element the player should be pointed at right now, or null for none
        CallToAction.Step CurrentStep()
        {
            switch (lesson)
            {
                case Lesson.Survey:
                    // one filter at a time: Temperature, then Water, then Albedo
                    if ((surveyed & Surveyed.Temperature) == 0) return TempFilterStep;
                    if ((surveyed & Surveyed.Water) == 0) return WaterFilterStep;
                    if ((surveyed & Surveyed.Albedo) == 0) return AlbedoFilterStep;
                    return null;
                case Lesson.Growth:
                    return usedTimeControls ? null : TickStep;
                case Lesson.Dna:
                    return openedTraits ? null : TraitsStep;
                default:
                    return null;
            }
        }

        void UpdateCallToAction()
        {
            if (callToAction == null) return;

            CallToAction.Step step = collapsed ? null : CurrentStep();
            if (step != null) callToAction.Show(step);
            else callToAction.Hide();
        }

        // ---------- Site A / B outlines ----------

        // Shows or hides the outlines and keeps them on their tiles. Only visible during the choose-a-site lesson
        void UpdateSiteMarkers()
        {
            bool show = lesson == Lesson.ChooseSite && !collapsed && FindSites() && Camera.main != null;

            if (markerRoot == null)
            {
                if (!show) return;
                BuildSiteMarkers();
            }

            if (markerRoot.gameObject.activeSelf != show) markerRoot.gameObject.SetActive(show);
            if (!show) return;

            PlaceMarker(markerA, siteA);
            PlaceMarker(markerB, siteB);

            // flash red, fade to black, fade back to red (unscaled time so it keeps pulsing while paused)
            float pulse = 0.5f + 0.5f * Mathf.Cos(Time.unscaledTime * Mathf.PI * 2f / MarkerPulseSeconds);
            Color color = Color.Lerp(Color.black, MarkerColor, pulse);
            foreach (Graphic g in markerGraphics) g.color = color;
        }

        // Searches the map once for the SiteSize x SiteSize blocks closest to the stats listed in the lesson
        bool FindSites()
        {
            if (sitesSearched) return sitesValid;
            sitesSearched = true;

            tilemap = FindMapTilemap();
            if (tilemap == null)
            {
                Debug.LogWarning("GameplayTutorial: no Tilemap found, so the Site A/B outlines can't be placed.");
                return false;
            }

            WorldGrid grid = ticks.Grid;
            gridHeight = grid.Height;
            Vector3Int boundsMin = tilemap.cellBounds.min;
            tileOrigin = new Vector2Int(boundsMin.x, boundsMin.y);

            // declared up front because the second search is skipped when the first fails
            float aTemp = 0f, aWater = 0f, bTemp = 0f, bWater = 0f;
            sitesValid = TryFindSite(grid, SiteATemp, SiteAWater, null, out siteA, out aTemp, out aWater)
                      && TryFindSite(grid, SiteBTemp, SiteBWater, siteA, out siteB, out bTemp, out bWater);

            if (sitesValid)
                Debug.Log($"GameplayTutorial: Site A at {siteA.x}, {siteA.y} averages {aTemp:0.0} °C, water {aWater:0.00}. " +
                          $"Site B at {siteB.x}, {siteB.y} averages {bTemp:0.0} °C, water {bWater:0.00}.");
            else
                Debug.LogWarning("GameplayTutorial: couldn't find two blocks for the Site A/B outlines.");

            return sitesValid;
        }

        // Picks the tilemap that covers the most cells, in this guide's scene
        Tilemap FindMapTilemap()
        {
            Tilemap best = null;
            int bestCells = 0;
            foreach (Tilemap t in FindObjectsByType<Tilemap>(FindObjectsInactive.Include))
            {
                if (t.gameObject.scene != gameObject.scene) continue;
                BoundsInt b = t.cellBounds;
                int cells = b.size.x * b.size.y;
                if (cells > bestCells)
                {
                    best = t;
                    bestCells = cells;
                }
            }
            return best;
        }

        // Scores every SiteSize x SiteSize block by how far its average temperature and water are from the targets,
        // with a small pull toward the middle of the map so both blocks stay on screen
        static bool TryFindSite(WorldGrid grid, float targetTemp, float targetWater, Vector2Int? avoid,
            out Vector2Int site, out float siteTemp, out float siteWater)
        {
            site = default;
            siteTemp = siteWater = 0f;

            var temperature = grid.GetField("temperature");
            var water = grid.GetField("water");
            int width = grid.Width, height = grid.Height;

            float bestScore = float.MaxValue;
            bool found = false;

            for (int y = SiteRadius; y < height - SiteRadius; y++)
            {
                for (int x = SiteRadius; x < width - SiteRadius; x++)
                {
                    // keep the second site clear of the first
                    if (avoid.HasValue &&
                        Mathf.Max(Mathf.Abs(x - avoid.Value.x), Mathf.Abs(y - avoid.Value.y)) < SiteSpacing)
                        continue;

                    float t = 0f, w = 0f;
                    for (int dy = -SiteRadius; dy <= SiteRadius; dy++)
                    {
                        for (int dx = -SiteRadius; dx <= SiteRadius; dx++)
                        {
                            int i = (y + dy) * width + (x + dx);
                            t += temperature[i];
                            w += water[i];
                        }
                    }
                    t /= SiteSize * SiteSize;
                    w /= SiteSize * SiteSize;

                    float dT = (t - targetTemp) / TempTolerance;
                    float dW = (w - targetWater) / WaterTolerance;
                    float cx = (x - width * 0.5f) / width;
                    float cy = (y - height * 0.5f) / height;
                    float score = dT * dT + dW * dW + 2f * (cx * cx + cy * cy);

                    if (score < bestScore)
                    {
                        bestScore = score;
                        site = new Vector2Int(x, y);
                        siteTemp = t;
                        siteWater = w;
                        found = true;
                    }
                }
            }
            return found;
        }

        // Builds both outlines under the guide canvas, behind the guide panel
        void BuildSiteMarkers()
        {
            var go = new GameObject("Site Markers", typeof(RectTransform));
            markerRoot = (RectTransform)go.transform;
            markerRoot.SetParent(guideCanvas.transform, false);
            markerRoot.anchorMin = Vector2.zero;
            markerRoot.anchorMax = Vector2.one;
            markerRoot.offsetMin = markerRoot.offsetMax = Vector2.zero;
            markerRoot.SetAsFirstSibling(); // draws under the panel and buttons

            markerA = BuildMarker(markerRoot, "A");
            markerB = BuildMarker(markerRoot, "B");
            markerGraphics = markerRoot.GetComponentsInChildren<Graphic>(true);
        }

        // One outline: four edge images and a letter above the top edge
        static RectTransform BuildMarker(Transform parent, string letter)
        {
            var root = (RectTransform)new GameObject($"Site {letter}", typeof(RectTransform)).transform;
            root.SetParent(parent, false);
            root.anchorMin = root.anchorMax = root.pivot = new Vector2(0.5f, 0.5f);

            const float t = MarkerThickness;
            AddEdge(root, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, t));
            AddEdge(root, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, t));
            AddEdge(root, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(t, 0f));
            AddEdge(root, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(t, 0f));

            TMP_Text label = AddLabel(root, "Letter", 34f, 0f, 0f, 60f, 40f, MarkerColor);
            label.text = letter;
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            RectTransform r = label.rectTransform;
            r.anchorMin = r.anchorMax = new Vector2(0.5f, 1f);
            r.pivot = new Vector2(0.5f, 0f);
            r.anchoredPosition = new Vector2(0f, 4f);
            r.sizeDelta = new Vector2(60f, 40f);

            return root;
        }

        static void AddEdge(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 size)
        {
            Image edge = AddImage(parent, name, MarkerColor);
            edge.raycastTarget = false;
            RectTransform r = edge.rectTransform;
            r.anchorMin = anchorMin;
            r.anchorMax = anchorMax;
            r.pivot = pivot;
            r.anchoredPosition = Vector2.zero;
            r.sizeDelta = size;
        }

        // Converts a SiteSize x SiteSize block (centered on site) from tile coordinates to screen, then to canvas space
        void PlaceMarker(RectTransform marker, Vector2Int site)
        {
            // lower-left tile of the block, flipped if the map's rows run the other way
            int row = flipMapRows ? gridHeight - 1 - site.y - SiteRadius : site.y - SiteRadius;
            var cell = new Vector3Int(tileOrigin.x + site.x - SiteRadius, tileOrigin.y + row, 0);

            Camera cam = Camera.main;
            Vector2 s0 = cam.WorldToScreenPoint(tilemap.CellToWorld(cell));
            Vector2 s1 = cam.WorldToScreenPoint(tilemap.CellToWorld(cell + new Vector3Int(SiteSize, SiteSize, 0)));

            // the guide canvas is screen space overlay, so no camera is passed
            var canvasRect = (RectTransform)guideCanvas.transform;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, s0, null, out Vector2 l0);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, s1, null, out Vector2 l1);

            Vector2 min = Vector2.Min(l0, l1);
            Vector2 max = Vector2.Max(l0, l1);
            marker.anchoredPosition = (min + max) * 0.5f;
            marker.sizeDelta = max - min;
        }

        // Hooks the script up to the UI already built on the prefab
        // Layout, fonts and colors all come from the prefab, so edit them there
        void WirePrefab()
        {
            if (guideCanvas == null)
                guideCanvas = GetComponent<Canvas>();

            guideCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            guideCanvas.overrideSorting = true;
            guideCanvas.sortingOrder = 10;

            firstButton.onClick.AddListener(SelectFirst);
            secondButton.onClick.AddListener(SelectSecond);

            if (hideButton != null)
                hideButton.onClick.AddListener(() => SetCollapsed(true));

            showButton.onClick.AddListener(() => SetCollapsed(false));
            showButton.gameObject.SetActive(false);
        }

        // FALLBACK ONLY: builds the default panel in code when the FieldGuide prefab is missing
        // edit panel layout and font sizes here
        void BuildPanel()
        {
            // draw over the map and scale the guide for different screen sizes
            guideCanvas = GetComponent<Canvas>();
            guideCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            guideCanvas.overrideSorting = true;
            guideCanvas.sortingOrder = 10;
            var scaler = GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

            // keep the panel near the bottom center of the screen
            panel = AddImage(transform, "Field Guide Panel", Surface).rectTransform;
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0f);
            panel.anchoredPosition = new Vector2(0f, 24f);
            panel.sizeDelta = new Vector2(850f, 368f);

            Image accent = AddImage(panel, "Top border", Accent);
            accent.raycastTarget = false;
            Place(accent.rectTransform, 0f, 364f, 850f, 4f);

            // place the headings, map legend, and live readings above the buttons
            title = AddLabel(panel, "Lesson title", 30f, 24f, 315f, 625f, 43f, Color.white);
            title.fontStyle = FontStyles.Bold;
            progress = AddLabel(panel, "Lesson progress", 19f, 650f, 315f, 176f, 43f, Muted);
            progress.alignment = TextAlignmentOptions.MidlineRight;
            explanation = AddLabel(panel, "Explanation", 22f, 24f, 231f, 802f, 82f, Color.white);
            legend = AddLabel(panel, "Map colors", 18f, 24f, 187f, 802f, 42f, Muted);
            readings = AddLabel(panel, "Readings", 20f, 24f, 116f, 802f, 68f, Muted);
            instruction = AddLabel(panel, "Next action", 22f, 24f, 59f, 802f, 56f, Accent);
            instruction.fontStyle = FontStyles.Bold;

            firstButton = AddButton(panel, "Primary action", 24f, 12f, 250f, Primary, SelectFirst);
            secondButton = AddButton(panel, "Secondary action", 286f, 12f, 250f, Secondary, SelectSecond);
            hideButton = AddButton(panel, "Hide guide", 713f, 12f, 113f, Secondary, () => SetCollapsed(true));
            SetButton(hideButton, "Hide");

            // put the reopen button outside the panel so hiding the panel does not hide the button
            showButton = AddButton(transform, "Show guide", 0f, 24f, 182f, Primary, () => SetCollapsed(false));
            var showRect = (RectTransform)showButton.transform;
            showRect.anchorMin = showRect.anchorMax = showRect.pivot = new Vector2(0.5f, 0f);
            SetButton(showButton, "Field guide");
            showButton.gameObject.SetActive(false);
        }

        // hides a button when the current screen has no label for it
        static void SetButton(Button button, string label)
        {
            bool visible = label != null;
            if (button.gameObject.activeSelf != visible) button.gameObject.SetActive(visible);
            if (label != null) button.GetComponentInChildren<TMP_Text>().text = label;
        }

        // builds the button and connects its click to the action for that slot
        static Button AddButton(Transform parent, string name, float x, float y, float width, Color color, UnityAction click)
        {
            Image image = AddImage(parent, name, color);
            Place(image.rectTransform, x, y, width, 42f);
            Button button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(click);
            AddLabel(image.transform, "Label", 20f, 4f, 0f, width - 8f, 42f, Color.white)
                .alignment = TextAlignmentOptions.Center;
            return button;
        }

        // makes a colored background or border for the guide
        static Image AddImage(Transform parent, string name, Color color)
        {
            Image image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            image.transform.SetParent(parent, false);
            image.color = color;
            return image;
        }

        // builds a text label with the size and position given by the panel layout
        static TMP_Text AddLabel(Transform parent, string name, float size, float x, float y, float width, float height, Color color)
        {
            var label = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(parent, false);
            Place(label.rectTransform, x, y, width, height);
            label.fontSize = size;
            label.color = color;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.raycastTarget = false; // let clicks reach the control underneath the text
            return label;
        }

        // measures the position from the bottom-left corner of the parent
        static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }
    }
}