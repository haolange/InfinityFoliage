using UnityEditor;
using UnityEngine;

namespace Landscape.FoliagePipeline.Editor
{
    public class MeshAssetWizard : ScriptableWizard
    {
        private MeshAsset meshAsset;

        public GameObject target;

        void OnWizardCreate()
        {
            MeshAsset.BuildMeshAsset(target, meshAsset);
        }

        public void SetMeshAsset(MeshAsset meshAsset)
        {
            this.meshAsset = meshAsset;
            this.target = meshAsset.target != null ? meshAsset.target : null;
        }
    }
}
