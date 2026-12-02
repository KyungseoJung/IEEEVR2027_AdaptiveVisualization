using UnityEngine;

namespace VRTasks
{
    /// <summary>Material palette shared by the environment and task apparatus (filled by the scene builder).</summary>
    [CreateAssetMenu(menuName = "VR Tasks/Task Materials")]
    public class TaskMaterials : ScriptableObject
    {
        [Header("Generic (Standard shader, tinted per object)")]
        public Material plastic;

        [Header("Metals")]
        public Material brushedSteel;
        public Material brightSteel;
        public Material darkMetal;

        [Header("Wood / surfaces")]
        public Material deskWood;
        public Material boardWood;
        public Material fabric;
        public Material wall;
        public Material floor;

        [Header("Decor prefabs")]
        public GameObject[] deskProps;
        public GameObject mountingScrew;
    }
}
