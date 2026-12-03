using UnityEngine;

namespace WorldSim
{
    // Testing only: plants a seed on every empty tile of the world grid when the button is pressed.
    public class PlantFillButton : MonoBehaviour
    {
        TickEngine tickEngine;
        PlantModel model;

        public void FillAllTiles()
        {
            if (tickEngine == null) tickEngine = FindFirstObjectByType<TickEngine>();
            if (model == null)
            {
                WorldBootstrap bootstrap = FindFirstObjectByType<WorldBootstrap>();
                if (bootstrap != null) model = bootstrap.Model;
            }

            if (tickEngine == null || tickEngine.Grid == null || model == null)
            {
                Debug.LogWarning("[PlantFillButton] No grid or plant model found yet.");
                return;
            }

            WorldGrid grid = tickEngine.Grid;
            int plantedCount = 0;

            for (int index = 0; index < grid.CellCount; index++)
            {
                // SeedTile skips tiles that already have a plant
                if (model.SeedTile(grid, index)) plantedCount++;
            }

            Debug.Log($"[PlantFillButton] Planted {plantedCount} seeds.");
        }
    }
}
