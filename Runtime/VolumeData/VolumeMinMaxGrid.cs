using System.Threading.Tasks;
using UnityEngine;

namespace MingRay
{
    /// <summary>
    /// Coarse grid of "bricks", storing the minimum and maximum (normalised) data value inside each brick.
    /// Used for empty space skipping. The value range of each brick is expanded by <see cref="PADDING"/> voxels,
    /// so that interpolated samples (trilinear and tricubic) taken inside the brick will always lie within the range.
    /// </summary>
    public class VolumeMinMaxGrid
    {
        public const int DEFAULT_BRICK_SIZE = 8;

        // Tricubic interpolation reads up to 2 voxels outside the sample's cell
        private const int PADDING = 2;

        public readonly int brickSize;
        public readonly int dimX, dimY, dimZ;
        public readonly int gridX, gridY, gridZ;
        public readonly float[] minValues;
        public readonly float[] maxValues;

        private VolumeMinMaxGrid(int brickSize, int dimX, int dimY, int dimZ)
        {
            this.brickSize = brickSize;
            this.dimX = dimX;
            this.dimY = dimY;
            this.dimZ = dimZ;
            gridX = (dimX + brickSize - 1) / brickSize;
            gridY = (dimY + brickSize - 1) / brickSize;
            gridZ = (dimZ + brickSize - 1) / brickSize;
            minValues = new float[gridX * gridY * gridZ];
            maxValues = new float[gridX * gridY * gridZ];
        }

        /// <summary>
        /// Creates the min/max grid. This is CPU intensive, so you probably want to call it from a background thread.
        /// </summary>
        public static VolumeMinMaxGrid Create(VolumeDataset dataset, int brickSize = DEFAULT_BRICK_SIZE)
        {
            VolumeMinMaxGrid grid = new VolumeMinMaxGrid(brickSize, dataset.dimX, dataset.dimY, dataset.dimZ);
            grid.Build(dataset.data, dataset.GetMinDataValue(), dataset.GetMaxDataValue());
            return grid;
        }

        // Separable min/max filter: reduce along X, then Y, then Z.
        private void Build(float[] data, float dataMin, float dataMax)
        {
            int B = brickSize;
            int sliceSize = dimX * dimY;

            // Pass 1: reduce X => [gridX, dimY, dimZ]
            float[] min1 = new float[gridX * dimY * dimZ];
            float[] max1 = new float[gridX * dimY * dimZ];
            Parallel.For(0, dimZ, z =>
            {
                for (int y = 0; y < dimY; y++)
                {
                    int rowOffset = y * dimX + z * sliceSize;
                    for (int bx = 0; bx < gridX; bx++)
                    {
                        int start = Mathf.Max(bx * B - PADDING, 0);
                        int end = Mathf.Min((bx + 1) * B + PADDING, dimX);
                        float mn = float.MaxValue, mx = float.MinValue;
                        for (int x = start; x < end; x++)
                        {
                            float v = data[rowOffset + x];
                            if (v < mn) mn = v;
                            if (v > mx) mx = v;
                        }
                        int i = bx + gridX * (y + dimY * z);
                        min1[i] = mn;
                        max1[i] = mx;
                    }
                }
            });

            // Pass 2: reduce Y => [gridX, gridY, dimZ]
            float[] min2 = new float[gridX * gridY * dimZ];
            float[] max2 = new float[gridX * gridY * dimZ];
            Parallel.For(0, dimZ, z =>
            {
                for (int by = 0; by < gridY; by++)
                {
                    int start = Mathf.Max(by * B - PADDING, 0);
                    int end = Mathf.Min((by + 1) * B + PADDING, dimY);
                    for (int bx = 0; bx < gridX; bx++)
                    {
                        float mn = float.MaxValue, mx = float.MinValue;
                        for (int y = start; y < end; y++)
                        {
                            int i = bx + gridX * (y + dimY * z);
                            if (min1[i] < mn) mn = min1[i];
                            if (max1[i] > mx) mx = max1[i];
                        }
                        int o = bx + gridX * (by + gridY * z);
                        min2[o] = mn;
                        max2[o] = mx;
                    }
                }
            });

            // Pass 3: reduce Z => [gridX, gridY, gridZ], and normalise to the same range as the data texture.
            float range = dataMax - dataMin;
            float invRange = range > 0.0f ? 1.0f / range : 0.0f;
            Parallel.For(0, gridZ, bz =>
            {
                int start = Mathf.Max(bz * B - PADDING, 0);
                int end = Mathf.Min((bz + 1) * B + PADDING, dimZ);
                for (int by = 0; by < gridY; by++)
                {
                    for (int bx = 0; bx < gridX; bx++)
                    {
                        float mn = float.MaxValue, mx = float.MinValue;
                        for (int z = start; z < end; z++)
                        {
                            int i = bx + gridX * (by + gridY * z);
                            if (min2[i] < mn) mn = min2[i];
                            if (max2[i] > mx) mx = max2[i];
                        }
                        int o = bx + gridX * (by + gridY * bz);
                        minValues[o] = (mn - dataMin) * invRange;
                        maxValues[o] = (mx - dataMin) * invRange;
                    }
                }
            });
        }
    }
}
