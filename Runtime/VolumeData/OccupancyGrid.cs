using UnityEngine;

namespace MingRay
{
    /// <summary>
    /// Per-brick occupancy texture used for empty space skipping.
    /// A brick is "occupied" if any sample inside it could be visible, given the current visibility window and transfer function.
    /// Built from a <see cref="VolumeMinMaxGrid"/>, and only rebuilt when something affecting visibility changes.
    /// </summary>
    public class OccupancyGrid
    {
        // Half-float precision of the data texture, plus some margin.
        private const float VALUE_EPSILON = 0.002f;

        private Texture3D texture;
        private byte[] occupancy;

        // Inputs of the last build (used to avoid unnecessary rebuilds)
        private VolumeMinMaxGrid sourceGrid;
        private bool[] visibleMask;
        private float minVal = float.NaN;
        private float maxVal = float.NaN;

        public Texture3D Texture => texture;

        /// <summary>Normalised (0-1) bounds of all occupied bricks.</summary>
        public Vector3 BoundsMin { get; private set; }
        public Vector3 BoundsMax { get; private set; }

        public bool HasOccupiedBricks { get; private set; }

        /// <summary>
        /// Update the occupancy grid, if any of the inputs changed.
        /// </summary>
        /// <param name="grid">Min/max grid of the dataset.</param>
        /// <param name="visibleMask">For each transfer function texel (along the density axis): whether it has non-zero opacity. If null, only the visibility window is used.</param>
        /// <param name="minVal">Lower limit of the visibility window.</param>
        /// <param name="maxVal">Upper limit of the visibility window.</param>
        /// <returns>True if the occupancy grid was rebuilt.</returns>
        public bool Update(VolumeMinMaxGrid grid, bool[] visibleMask, float minVal, float maxVal)
        {
            if (texture != null && grid == sourceGrid && minVal == this.minVal && maxVal == this.maxVal && MaskEquals(visibleMask, this.visibleMask))
                return false;

            sourceGrid = grid;
            this.visibleMask = visibleMask != null ? (bool[])visibleMask.Clone() : null;
            this.minVal = minVal;
            this.maxVal = maxVal;
            Rebuild();
            return true;
        }

        public void Release()
        {
            if (texture != null)
                Object.DestroyImmediate(texture);
            texture = null;
            sourceGrid = null;
        }

        private void Rebuild()
        {
            VolumeMinMaxGrid grid = sourceGrid;
            int numBricks = grid.gridX * grid.gridY * grid.gridZ;
            if (occupancy == null || occupancy.Length != numBricks)
                occupancy = new byte[numBricks];

            // Prefix sum of visible TF texels, for O(1) "any visible texel in range" queries.
            int[] visiblePrefix = null;
            int maskWidth = 0;
            if (visibleMask != null)
            {
                maskWidth = visibleMask.Length;
                visiblePrefix = new int[maskWidth + 1];
                for (int i = 0; i < maskWidth; i++)
                    visiblePrefix[i + 1] = visiblePrefix[i] + (visibleMask[i] ? 1 : 0);
            }

            Vector3Int occMin = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
            Vector3Int occMax = new Vector3Int(-1, -1, -1);

            for (int z = 0; z < grid.gridZ; z++)
            {
                for (int y = 0; y < grid.gridY; y++)
                {
                    for (int x = 0; x < grid.gridX; x++)
                    {
                        int i = x + grid.gridX * (y + grid.gridY * z);
                        float lo = Mathf.Max(grid.minValues[i] - VALUE_EPSILON, minVal);
                        float hi = Mathf.Min(grid.maxValues[i] + VALUE_EPSILON, maxVal);
                        bool occupied = lo <= hi;
                        if (occupied && visiblePrefix != null)
                        {
                            // The TF texture is bilinearly sampled: a value v reads texels floor(v*W - 0.5) and the one after it.
                            int texelLo = Mathf.Clamp(Mathf.FloorToInt(lo * maskWidth - 0.5f), 0, maskWidth - 1);
                            int texelHi = Mathf.Clamp(Mathf.FloorToInt(hi * maskWidth - 0.5f) + 1, 0, maskWidth - 1);
                            occupied = visiblePrefix[texelHi + 1] - visiblePrefix[texelLo] > 0;
                        }
                        occupancy[i] = occupied ? (byte)255 : (byte)0;
                        if (occupied)
                        {
                            occMin = Vector3Int.Min(occMin, new Vector3Int(x, y, z));
                            occMax = Vector3Int.Max(occMax, new Vector3Int(x, y, z));
                        }
                    }
                }
            }

            HasOccupiedBricks = occMax.x >= 0;
            if (HasOccupiedBricks)
            {
                Vector3 dim = new Vector3(grid.dimX, grid.dimY, grid.dimZ);
                BoundsMin = Vector3.Scale((Vector3)occMin * grid.brickSize, new Vector3(1.0f / dim.x, 1.0f / dim.y, 1.0f / dim.z));
                BoundsMax = Vector3.Min(Vector3.Scale((Vector3)(occMax + Vector3Int.one) * grid.brickSize, new Vector3(1.0f / dim.x, 1.0f / dim.y, 1.0f / dim.z)), Vector3.one);
            }
            else
            {
                // Degenerate box outside the volume => no ray will hit it.
                BoundsMin = new Vector3(-10.0f, -10.0f, -10.0f);
                BoundsMax = new Vector3(-10.0f, -10.0f, -10.0f);
            }

            if (texture == null || texture.width != grid.gridX || texture.height != grid.gridY || texture.depth != grid.gridZ)
            {
                if (texture != null)
                    Object.DestroyImmediate(texture);
                texture = new Texture3D(grid.gridX, grid.gridY, grid.gridZ, TextureFormat.R8, false);
                texture.name = "OccupancyGrid";
                texture.filterMode = FilterMode.Point;
                texture.wrapMode = TextureWrapMode.Clamp;
                texture.hideFlags = HideFlags.DontSave;
            }
            texture.SetPixelData(occupancy, 0);
            texture.Apply(false, false);
        }

        private static bool MaskEquals(bool[] a, bool[] b)
        {
            if (a == null || b == null)
                return a == b;
            if (a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }
    }
}
