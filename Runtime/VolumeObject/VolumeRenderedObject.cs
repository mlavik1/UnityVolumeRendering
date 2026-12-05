using openDicom.Encoding;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

namespace MingRay
{
    [MovedFrom(true, sourceNamespace: "UnityVolumeRendering")]
    [ExecuteInEditMode]
    public class VolumeRenderedObject : MonoBehaviour
    {
        [SerializeField, HideInInspector]
        public TransferFunction transferFunction;

        [SerializeField, HideInInspector]
        public TransferFunction2D transferFunction2D;

        [SerializeField, HideInInspector]
        public VolumeDataset dataset;

        [SerializeField, HideInInspector]
        public MeshRenderer meshRenderer;

        [SerializeField, HideInInspector]
        public GameObject volumeContainerObject;

        [SerializeField, HideInInspector]
        private RenderMode renderMode;

        [SerializeField, HideInInspector]
        private TFRenderMode tfRenderMode;

        [SerializeField, HideInInspector]
        private bool lightingEnabled;

        [SerializeField, HideInInspector]
        private LightSource lightSource;

        [SerializeField, HideInInspector]
        private VolumeDataset secondaryDataset;

        [SerializeField, HideInInspector]
        private TransferFunction secondaryTransferFunction;

        [SerializeField, HideInInspector]
        private List<SegmentationLabel> segmentationLabels = new List<SegmentationLabel>();

        [SerializeField, HideInInspector]
        private OverlayType overlayType = OverlayType.None;

        [SerializeField, HideInInspector]
        private SegmentationRenderMode segmentationRenderMode = SegmentationRenderMode.OverlayColour;

        // Minimum and maximum gradient threshold for lighting contribution. Values below min will be unlit, and between min and max will be partly shaded.
        [SerializeField, HideInInspector]
        private Vector2 gradientLightingThreshold = new Vector2(0.005f, 0.02f);

        // Gradient magnitude threshold. Voxels with gradient magnitude less than this will not be rendered in isosurface rendering mode.
        [SerializeField, HideInInspector]
        private float minGradient = 0.01f;

        // Minimum/maximum data value threshold for rendering. Values outside of this range will not be rendered.
        [SerializeField, HideInInspector]
        private Vector2 visibilityWindow = new Vector2(0.0f, 1.0f);

        // Early ray termination
        [SerializeField, HideInInspector]
        private bool rayTerminationEnabled = true;

        // Tri-cubic interpolation of data texture (expensive, but looks better)
        [SerializeField, HideInInspector]
        private bool cubicInterpolationEnabled = false;

        // Sampling rate multiplier, which affects how many samples are calculated for each ray. Lower values yield better peformance at the cost of visual quality.
        [SerializeField, HideInInspector]
        private float samplingRateMultiplier = 1.0f;

        [SerializeField, HideInInspector]
        private GradientType gradientType = GradientType.CentralDifference;

        // Empty space skipping: Skip regions of the volume that are known to be invisible (requires some pre-processing).
        [SerializeField, HideInInspector]
        private bool emptySpaceSkippingEnabled = false;

        [System.NonSerialized]
        private VolumeMinMaxGrid minMaxGrid = null;
        [System.NonSerialized]
        private OccupancyGrid occupancyGrid = null;
        [System.NonSerialized]
        private Object lastOccupancyTF = null;
        [System.NonSerialized]
        private int lastOccupancyTFVersion = -1;
        [System.NonSerialized]
        private bool emptySpaceSkippingRefreshPending = false;

        private CrossSectionManager crossSectionManager;

        private SemaphoreSlim updateMatLock = new SemaphoreSlim(1, 1);

        public SlicingPlane CreateSlicingPlane()
        {
            GameObject sliceRenderingPlane = GameObject.Instantiate(Resources.Load<GameObject>("SlicingPlane"));
            sliceRenderingPlane.transform.parent = this.volumeContainerObject.transform;
            sliceRenderingPlane.transform.localPosition = Vector3.zero;
            sliceRenderingPlane.transform.localRotation = Quaternion.identity;
            sliceRenderingPlane.transform.localScale = Vector3.one * 0.1f; // TODO: Change the plane mesh instead and use Vector3.one
            MeshRenderer sliceMeshRend = sliceRenderingPlane.GetComponent<MeshRenderer>();
            sliceMeshRend.material = new Material(ShaderFactory.GetSliceRenderingShader());
            Material sliceMat = sliceRenderingPlane.GetComponent<MeshRenderer>().sharedMaterial;
            sliceMat.SetTexture("_DataTex", dataset.GetDataTexture());
            sliceMat.SetTexture("_TFTex", transferFunction.GetTexture());
            sliceMat.SetMatrix("_parentInverseMat", transform.worldToLocalMatrix);
            sliceMat.SetMatrix("_planeMat", Matrix4x4.TRS(sliceRenderingPlane.transform.position, sliceRenderingPlane.transform.rotation, transform.lossyScale)); // TODO: allow changing scale

            SlicingPlane slicingPlaneComp = sliceRenderingPlane.GetComponent<SlicingPlane>();
            slicingPlaneComp.targetObject = this;
            return slicingPlaneComp;
        }

        public OverlayType GetOverlayType()
        {
            return this.overlayType;
        }

        public void SetOverlayType(OverlayType overlayType)
        {
            this.overlayType = overlayType;
            this.UpdateMaterialProperties();
        }

        public TransferFunction GetSecondaryTransferFunction()
        {
            return this.secondaryTransferFunction;
        }

        public void SetSecondaryTransferFunction(TransferFunction tf)
        {
            this.secondaryTransferFunction = tf;
            UpdateMaterialProperties();
        }

        public void SetOverlayDataset(VolumeDataset dataset)
        {
            if (dataset != null)
            {
                this.overlayType = OverlayType.Overlay;
            }
            else if(this.overlayType == OverlayType.Overlay)
            {
                this.overlayType = OverlayType.None;
            }
            this.secondaryDataset = dataset;
            UpdateMaterialProperties();
        }

        public SegmentationRenderMode GetSegmentationRenderMode()
        {
            return segmentationRenderMode;
        }

        public void SetSegmentationRenderMode(SegmentationRenderMode mode)
        {
            if (mode != segmentationRenderMode)
            {
                segmentationRenderMode = mode;
                UpdateMaterialProperties();
            }
        }

        public List<SegmentationLabel> GetSegmentationLabels()
        {
            return segmentationLabels;
        }

        public void SetSegmentationLabels(List<SegmentationLabel> labels)
        {
            this.segmentationLabels = labels;
            UpdateSegmentationLabels();
        }

        public void AddSegmentation(VolumeDataset dataset, List<SegmentationLabel> labels)
        {
            if (secondaryDataset != null && dataset.data.Length != secondaryDataset.data.Length)
            {
                Debug.LogError("Can't add segmentation with different dimension than original dataset.");
                return;
            }

            overlayType = OverlayType.Segmentation;

            int lastSegmentationId = segmentationLabels.Count > 0 ? segmentationLabels.Max(l => l.id) : 0;

            if (segmentationLabels.Count == 0)
            {
                secondaryDataset = dataset;
            }
            else
            {
                for (int i = 0; i < dataset.data.Length; i++)
                {
                    int value = Mathf.RoundToInt(dataset.data[i]);
                    if (value > 0)
                    {
                        secondaryDataset.data[i] = lastSegmentationId + value;
                    }
                }
            }
            secondaryDataset.RecalculateBounds();
            secondaryDataset.RecreateDataTexture();
            secondaryDataset.GetDataTexture().filterMode = FilterMode.Point;

            foreach (SegmentationLabel label in labels)
            {
                SegmentationLabel segmentationLabel = label;
                segmentationLabel.id = segmentationLabel.id + lastSegmentationId;
                segmentationLabels.Add(segmentationLabel);
            }
            UpdateSegmentationLabels();
        }

        public void RemoveSegmentation(int id)
        {
            int segmentationIndex = segmentationLabels.FindIndex(s => s.id == id);
            if (segmentationIndex != -1)
            {
                segmentationLabels.RemoveAt(segmentationIndex);
            }
            else
            {
                Debug.LogError($"Segmentation not found: {id}");
            }
            for (int i = 0; i < secondaryDataset.data.Length; i++)
            {
                secondaryDataset.data[i] = secondaryDataset.data[i] == id ? 0 : secondaryDataset.data[i];
            }
            secondaryDataset.RecalculateBounds();
            secondaryDataset.RecreateDataTexture();
            secondaryDataset.GetDataTexture().filterMode = FilterMode.Point;
            UpdateSegmentationLabels();
        }

        public void ClearSegmentations()
        {
            if (overlayType == OverlayType.Segmentation)
            {
                secondaryDataset = null;
                secondaryTransferFunction = null;
                overlayType = OverlayType.None;
            }
            segmentationLabels.Clear();
            UpdateMaterialProperties();
        }

        public void UpdateSegmentationLabels()
        {
            if (segmentationLabels.Count == 0)
            {
                UpdateMaterialProperties();
                return;
            }

            segmentationLabels.OrderBy(l => l.id);
            if (secondaryTransferFunction == null)
            {
                secondaryTransferFunction = ScriptableObject.CreateInstance<TransferFunction>();
            }
            secondaryTransferFunction.alphaControlPoints.Clear();
            secondaryTransferFunction.colourControlPoints.Clear();
            int maxSegmentationId = segmentationLabels[segmentationLabels.Count - 1].id;
            float minDataValue = secondaryDataset.GetMinDataValue();
            float maxDataValue = secondaryDataset.GetMaxDataValue();
            secondaryTransferFunction.alphaControlPoints.Add(new TFAlphaControlPoint(0.0f, 0.0f));
            for (int i = 0; i < segmentationLabels.Count; i++)
            {
                SegmentationLabel segmentationLabel = segmentationLabels[i];
                float t = segmentationLabel.id / maxDataValue;
                float segmAlpha = segmentationLabel.colour.a;
                secondaryTransferFunction.colourControlPoints.Add(new TFColourControlPoint(t, segmentationLabel.colour));
                if (t > 0.0f)
                    secondaryTransferFunction.alphaControlPoints.Add(new TFAlphaControlPoint(Mathf.Max(t - 0.001f, 0.0f), segmAlpha));
                secondaryTransferFunction.alphaControlPoints.Add(new TFAlphaControlPoint(t, segmAlpha));
                if (i == segmentationLabels.Count - 1)
                    secondaryTransferFunction.alphaControlPoints.Add(new TFAlphaControlPoint(1.0f, segmAlpha));
                else
                    secondaryTransferFunction.alphaControlPoints.Add(new TFAlphaControlPoint(t + 0.001f, segmAlpha));
            }
            secondaryTransferFunction.GenerateTexture();
            secondaryTransferFunction.GetTexture().filterMode = FilterMode.Point;
            UpdateMaterialProperties();
        }

        public void SetRenderMode(RenderMode mode)
        {
            Task task = SetRenderModeAsync(mode);
        }

        public async Task SetRenderModeAsync(RenderMode mode, IProgressHandler progressHandler = null)
        {
            if (renderMode != mode)
            {
                renderMode = mode;
                SetVisibilityWindow(0.0f, 1.0f); // reset visibility window
            }
            await UpdateMaterialPropertiesAsync(progressHandler);
        }

        public void NormaliseScale()
        {
            float maxScale = Mathf.Max(dataset.scale.x, dataset.scale.y, dataset.scale.z);
            transform.localScale = Vector3.one / maxScale;
        }

        public void SetTransferFunctionMode(TFRenderMode mode)
        {
            Task task = SetTransferFunctionModeAsync(mode);
        }

        public async Task SetTransferFunctionModeAsync(TFRenderMode mode, IProgressHandler progressHandler = null)
        {
            if (progressHandler == null)
                progressHandler = NullProgressHandler.instance;

            progressHandler.StartStage(0.3f, "Generating transfer function texture");
            tfRenderMode = mode;
            if (tfRenderMode == TFRenderMode.TF1D && transferFunction != null)
                transferFunction.GenerateTexture();
            else if (transferFunction2D != null)
                transferFunction2D.GenerateTexture();
            progressHandler.EndStage();
            
            progressHandler.StartStage(0.7f, "Updating material properties");
            await UpdateMaterialPropertiesAsync(progressHandler);
            progressHandler.EndStage();
        }

        public TFRenderMode GetTransferFunctionMode()
        {
            return tfRenderMode;
        }

        public RenderMode GetRenderMode()
        {
            return renderMode;
        }

        public bool GetLightingEnabled()
        {
            return lightingEnabled;
        }

        public LightSource GetLightSource()
        {
            return lightSource;
        }

        public CrossSectionManager GetCrossSectionManager()
        {
            if (crossSectionManager == null)
                crossSectionManager = GetComponent<CrossSectionManager>();
            if (crossSectionManager == null)
                crossSectionManager = gameObject.AddComponent<CrossSectionManager>();
            return crossSectionManager;
        }

        public void SetLightingEnabled(bool enable)
        {
            if (enable != lightingEnabled)
            {
                lightingEnabled = enable;
                UpdateMaterialProperties();
            }
        }

        public async Task SetLightingEnabledAsync(bool enable, IProgressHandler progressHandler = null)
        {
            if (enable != lightingEnabled)
            {
                lightingEnabled = enable;
                await UpdateMaterialPropertiesAsync(progressHandler);
            }
        }

        public void SetLightSource(LightSource source)
        {
            if (lightSource != source)
            {
                lightSource = source;
                UpdateMaterialProperties();
            }
        }

        public GradientType GetGradientType()
        {
            return this.gradientType;
        }

        public void SetGradientType(GradientType gradientType)
        {
             _ = SetGradientTypeAsync(gradientType);
        }

        public async Task SetGradientTypeAsync(GradientType gradientType, IProgressHandler progressHandler = null)
        {
            if (gradientType != this.gradientType)
            {
                this.gradientType = gradientType;
                if (NeedsGradients())
                {
                    await dataset.RegenerateGradientTextureAsync(gradientType, progressHandler);
                    await UpdateMaterialPropertiesAsync();
                }
            }
        }

        public void SetGradientLightingThreshold(Vector2 threshold)
        {
            if (gradientLightingThreshold != threshold)
            {
                gradientLightingThreshold = threshold;
                UpdateMaterialProperties();
            }
        }

        public Vector2 GetGradientLightingThreshold()
        {
            return gradientLightingThreshold;
        }

        public void SetGradientVisibilityThreshold(float min)
        {
            if (minGradient != min)
            {
                minGradient = min;
                UpdateMaterialProperties();
            }
        }

        public float GetGradientVisibilityThreshold()
        {
            return minGradient;
        }

        public void SetVisibilityWindow(float min, float max)
        {
            SetVisibilityWindow(new Vector2(min, max));
        }

        public void SetVisibilityWindow(Vector2 window)
        {
            if (window != visibilityWindow)
            {
                visibilityWindow = window;
                UpdateMaterialProperties();
            }
        }

        public Vector2 GetVisibilityWindow()
        {
            return visibilityWindow;
        }

        public bool GetRayTerminationEnabled()
        {
            return rayTerminationEnabled;
        }

        public void SetRayTerminationEnabled(bool enable)
        {
            if (enable != rayTerminationEnabled)
            {
                rayTerminationEnabled = enable;
                UpdateMaterialProperties();
            }
        }

        [System.Obsolete("Back-to-front rendering no longer supported")]
        public bool GetDVRBackwardEnabled()
        {
            return false;
        }

        [System.Obsolete("Back-to-front rendering no longer supported")]
        public void SetDVRBackwardEnabled(bool enable)
        {
            Debug.LogWarning("Back-to-front rendering no longer supported");
        }

        public bool GetCubicInterpolationEnabled()
        {
            return cubicInterpolationEnabled;
        }

        public void SetCubicInterpolationEnabled(bool enable)
        {
            if (enable != cubicInterpolationEnabled)
            {
                cubicInterpolationEnabled = enable;
                UpdateMaterialProperties();
            }
        }

        public bool GetEmptySpaceSkippingEnabled()
        {
            return emptySpaceSkippingEnabled;
        }

        /// <summary>
        /// Enable/disable empty space skipping.
        /// When enabled, a coarse grid of the volume is used to skip regions that are invisible (based on the visibility window and transfer function).
        /// This can significantly improve performance for datasets with a lot of empty space, but requires some pre-processing on the CPU.
        /// Not used when an overlay volume is rendered.
        /// </summary>
        public void SetEmptySpaceSkippingEnabled(bool enable)
        {
            if (enable != emptySpaceSkippingEnabled)
            {
                emptySpaceSkippingEnabled = enable;
                UpdateMaterialProperties();
            }
        }

        public float GetSamplingRateMultiplier()
        {
            return samplingRateMultiplier;
        }

        public void SetSamplingRateMultiplier(float value)
        {
            if (value != samplingRateMultiplier)
            {
                samplingRateMultiplier = value;
                UpdateMaterialProperties();
            }
        }

        public void SetTransferFunction(TransferFunction tf)
        {
            this.transferFunction = tf;
            UpdateMaterialProperties();
        }

        public async Task SetTransferFunctionAsync(TransferFunction tf, IProgressHandler progressHandler = null)
        {
            if (meshRenderer.sharedMaterial == null)
            {
                meshRenderer.sharedMaterial = MaterialFactory.CreateMaterialDVR(dataset);
            }
            if (transferFunction == null)
            {
                transferFunction = TransferFunctionDatabase.CreateTransferFunction();
            }

            this.transferFunction = tf;
            await UpdateMaterialPropertiesAsync(progressHandler);
        }

        public void UpdateMaterialProperties(IProgressHandler progressHandler = null)
        {
            Task task = UpdateMaterialPropertiesAsync(progressHandler);
        }

        private async Task UpdateMaterialPropertiesAsync(IProgressHandler progressHandler = null)
        {
            await updateMatLock.WaitAsync();

            try
            {
                bool useGradientTexture = NeedsGradients();
                Texture3D dataTexture = await dataset.GetDataTextureAsync(progressHandler);
                Texture3D gradientTexture = useGradientTexture ? await dataset.GetGradientTextureAsync(progressHandler) : null;
                Texture3D secondaryDataTexture = secondaryDataset ? await secondaryDataset?.GetDataTextureAsync(progressHandler) : null;
                if (emptySpaceSkippingEnabled)
                    minMaxGrid = await dataset.GetMinMaxGridAsync(progressHandler);
                UpdateMatInternal(dataTexture, gradientTexture, secondaryDataTexture);
                UpdateEmptySpaceSkipping();
            }
            finally
            {
                emptySpaceSkippingRefreshPending = false;
                updateMatLock.Release();
            }
        }

        private void UpdateMatInternal(Texture3D dataTexture, Texture3D gradientTexture, Texture3D secondaryDataTexture)
        {
            if (dataTexture != null)
            {
                meshRenderer.sharedMaterial.SetTexture("_DataTex", dataTexture);
            }

            if (gradientTexture != null)
            {
                meshRenderer.sharedMaterial.SetTexture("_GradientTex", gradientTexture);
            }

            if (overlayType != OverlayType.None && secondaryDataTexture != null)
            {
                Texture2D secondaryTF = secondaryTransferFunction.GetTexture();
                meshRenderer.sharedMaterial.SetTexture("_SecondaryDataTex", secondaryDataTexture);
                meshRenderer.sharedMaterial.SetTexture("_SecondaryTFTex", secondaryTF);
                if (overlayType == OverlayType.Segmentation && segmentationRenderMode == SegmentationRenderMode.Isolate)
                {
                    meshRenderer.sharedMaterial.EnableKeyword("MULTIVOLUME_ISOLATE");
                    meshRenderer.sharedMaterial.DisableKeyword("MULTIVOLUME_OVERLAY");
                }
                else
                {
                    meshRenderer.sharedMaterial.EnableKeyword("MULTIVOLUME_OVERLAY");
                    meshRenderer.sharedMaterial.DisableKeyword("MULTIVOLUME_ISOLATE");
                }
            }
            else
            {
                meshRenderer.sharedMaterial.DisableKeyword("MULTIVOLUME_OVERLAY");
                meshRenderer.sharedMaterial.DisableKeyword("MULTIVOLUME_ISOLATE");
            }

            if (meshRenderer.sharedMaterial.GetTexture("_NoiseTex") == null)
            {
                const int noiseDimX = 512;
                const int noiseDimY = 512;
                Texture2D noiseTexture = NoiseTextureGenerator.GenerateNoiseTexture(noiseDimX, noiseDimY);
                meshRenderer.sharedMaterial.SetTexture("_NoiseTex", noiseTexture);
            }

            if (tfRenderMode == TFRenderMode.TF2D)
            {
                meshRenderer.sharedMaterial.SetTexture("_TFTex", transferFunction2D.GetTexture());
                meshRenderer.sharedMaterial.EnableKeyword("TF2D_ON");
            }
            else
            {
                meshRenderer.sharedMaterial.SetTexture("_TFTex", transferFunction.GetTexture());
                meshRenderer.sharedMaterial.DisableKeyword("TF2D_ON");
            }

            if (lightingEnabled)
                meshRenderer.sharedMaterial.EnableKeyword("LIGHTING_ON");
            else
                meshRenderer.sharedMaterial.DisableKeyword("LIGHTING_ON");

            if (lightSource == LightSource.SceneMainLight)
                meshRenderer.sharedMaterial.EnableKeyword("USE_MAIN_LIGHT");
            else
                meshRenderer.sharedMaterial.DisableKeyword("USE_MAIN_LIGHT");

            switch (renderMode)
            {
                case RenderMode.DirectVolumeRendering:
                    {
                        meshRenderer.sharedMaterial.EnableKeyword("MODE_DVR");
                        meshRenderer.sharedMaterial.DisableKeyword("MODE_MIP");
                        meshRenderer.sharedMaterial.DisableKeyword("MODE_SURF");
                        break;
                    }
                case RenderMode.MaximumIntensityProjectipon:
                    {
                        meshRenderer.sharedMaterial.DisableKeyword("MODE_DVR");
                        meshRenderer.sharedMaterial.EnableKeyword("MODE_MIP");
                        meshRenderer.sharedMaterial.DisableKeyword("MODE_SURF");
                        break;
                    }
                case RenderMode.IsosurfaceRendering:
                    {
                        meshRenderer.sharedMaterial.DisableKeyword("MODE_DVR");
                        meshRenderer.sharedMaterial.DisableKeyword("MODE_MIP");
                        meshRenderer.sharedMaterial.EnableKeyword("MODE_SURF");
                        break;
                    }
            }

            meshRenderer.sharedMaterial.SetFloat("_MinVal", visibilityWindow.x);
            meshRenderer.sharedMaterial.SetFloat("_MaxVal", visibilityWindow.y);
            meshRenderer.sharedMaterial.SetFloat("_SamplingRateMultiplier", samplingRateMultiplier);
            meshRenderer.sharedMaterial.SetFloat("_MinGradient", minGradient);
            meshRenderer.sharedMaterial.SetFloat("_LightingGradientThresholdStart", gradientLightingThreshold.x);
            meshRenderer.sharedMaterial.SetFloat("_LightingGradientThresholdEnd", gradientLightingThreshold.y);
            meshRenderer.sharedMaterial.SetVector("_TextureSize", new Vector3(dataset.dimX, dataset.dimY, dataset.dimZ));

            if (rayTerminationEnabled)
                meshRenderer.sharedMaterial.EnableKeyword("RAY_TERMINATE_ON");
            else
                meshRenderer.sharedMaterial.DisableKeyword("RAY_TERMINATE_ON");

            if (cubicInterpolationEnabled)
                meshRenderer.sharedMaterial.EnableKeyword("CUBIC_INTERPOLATION_ON");
            else
                meshRenderer.sharedMaterial.DisableKeyword("CUBIC_INTERPOLATION_ON");
        }

        private void UpdateEmptySpaceSkipping()
        {
            Material material = meshRenderer.sharedMaterial;

            // Overlay volumes can make otherwise invisible regions visible, so skipping based on the primary volume is not safe.
            bool overlayActive = material.IsKeywordEnabled("MULTIVOLUME_OVERLAY");
            if (!emptySpaceSkippingEnabled || overlayActive || minMaxGrid == null)
            {
                material.DisableKeyword("EMPTY_SPACE_SKIPPING_ON");
                return;
            }

            if (occupancyGrid == null)
                occupancyGrid = new OccupancyGrid();

            // In DVR mode, visibility depends on the transfer function. In MIP and isosurface mode, only the visibility window matters.
            bool[] visibleMask = null;
            if (renderMode == RenderMode.DirectVolumeRendering)
            {
                lastOccupancyTF = GetActiveTransferFunction(out lastOccupancyTFVersion);
                visibleMask = GetVisibleTransferFunctionMask();
            }
            occupancyGrid.Update(minMaxGrid, visibleMask, visibilityWindow.x, visibilityWindow.y);

            material.SetTexture("_OccupancyTex", occupancyGrid.Texture);
            material.SetVector("_OccupancyGridSize", new Vector3(minMaxGrid.gridX, minMaxGrid.gridY, minMaxGrid.gridZ));
            material.SetVector("_OccupancyBrickScale", new Vector3(minMaxGrid.dimX, minMaxGrid.dimY, minMaxGrid.dimZ) / minMaxGrid.brickSize);
            material.SetVector("_OccupiedBoundsMin", occupancyGrid.BoundsMin);
            material.SetVector("_OccupiedBoundsMax", occupancyGrid.BoundsMax);
            material.EnableKeyword("EMPTY_SPACE_SKIPPING_ON");
        }

        private Object GetActiveTransferFunction(out int version)
        {
            if (tfRenderMode == TFRenderMode.TF2D)
            {
                version = transferFunction2D != null ? transferFunction2D.Version : -1;
                return transferFunction2D;
            }
            version = transferFunction != null ? transferFunction.Version : -1;
            return transferFunction;
        }

        // For each transfer function texel along the density axis: whether it has any non-zero opacity (for any gradient magnitude, in the 2D case).
        private bool[] GetVisibleTransferFunctionMask()
        {
            Texture2D tfTexture = tfRenderMode == TFRenderMode.TF2D ? transferFunction2D?.GetTexture() : transferFunction?.GetTexture();
            if (tfTexture == null)
                return null;

            int width = tfTexture.width;
            int height = tfTexture.height;
            Color[] pixels = tfTexture.GetPixels();
            bool[] mask = new bool[width];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    if (pixels[x + y * width].a > 0.0f)
                        mask[x] = true;
                }
            }
            return mask;
        }

        // Detects changes that require the occupancy grid to be updated, but which are not reported to this object
        //  (such as the transfer function being edited in the transfer function editor).
        private void PollEmptySpaceSkipping()
        {
            if (!emptySpaceSkippingEnabled || dataset == null || meshRenderer == null || meshRenderer.sharedMaterial == null)
                return;

            // The grid is not serialised, so it needs to be rebuilt after a domain reload.
            if (minMaxGrid == null)
            {
                if (!emptySpaceSkippingRefreshPending)
                {
                    emptySpaceSkippingRefreshPending = true;
                    UpdateMaterialProperties();
                }
                return;
            }

            // Not in use (overlay volume active)
            if (!meshRenderer.sharedMaterial.IsKeywordEnabled("EMPTY_SPACE_SKIPPING_ON"))
                return;

            if (renderMode == RenderMode.DirectVolumeRendering)
            {
                Object tf = GetActiveTransferFunction(out int tfVersion);
                if (tf != lastOccupancyTF || tfVersion != lastOccupancyTFVersion)
                    UpdateEmptySpaceSkipping();
            }
        }

        private void Awake()
        {
            // TODO: Remove this after some time. This is to avoid breaking old serialised objects from before volumeContainerObject was added.
            EnsureVolumeContainerRef();
        }

        private void Start()
        {
            UpdateMaterialProperties();
        }

        private void OnEnable()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update += OnEditorUpdate;
#endif
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= OnEditorUpdate;
#endif
        }

        private void OnDestroy()
        {
            occupancyGrid?.Release();
            occupancyGrid = null;
        }

        private void Update()
        {
            if (Application.isPlaying)
                PollEmptySpaceSkipping();
        }

#if UNITY_EDITOR
        private void OnEditorUpdate()
        {
            if (this != null && !Application.isPlaying)
                PollEmptySpaceSkipping();
        }
#endif

        public void OnValidate()
        {
            // TODO: Remove this after some time. This is to avoid breaking old serialised objects from before volumeContainerObject was added.
            EnsureVolumeContainerRef();
        }

        private void EnsureVolumeContainerRef()
        {
            if (volumeContainerObject == null)
            {
                Debug.LogWarning("VolumeContainer missing. This is expected if the object was saved with an old version of the plugin. Please re-save it.");
                Transform trans = this.transform.Find("VolumeContainer");
                if (trans == null)
                    trans = this.transform.GetComponentInChildren<MeshRenderer>(true)?.transform;
                if (trans)
                    volumeContainerObject = trans.gameObject;
            }
        }

        private bool NeedsGradients()
        {
            return lightingEnabled || tfRenderMode == TFRenderMode.TF2D || renderMode == RenderMode.IsosurfaceRendering;
        }
    }
}
