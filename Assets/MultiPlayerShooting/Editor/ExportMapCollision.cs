using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ExportMapCollision
{
    [MenuItem("Tools/Export Map Collision")]
    private static void Export()
    {
        var numbers = new List<double>();
        foreach (GameObject root in SceneManager.GetActiveScene().GetRootGameObjects())
            foreach (Collider c in root.GetComponentsInChildren<Collider>())
            {
                if (c is not MeshCollider mc || mc.sharedMesh == null)
                {
                    Debug.LogWarning($"[Map] Skipped {c.name}: only mesh colliders are exported", c);
                    continue;
                }
                Vector3[] verts = mc.sharedMesh.vertices;
                foreach (int i in mc.sharedMesh.triangles)
                {
                    Vector3 p = mc.transform.TransformPoint(verts[i]);
                    numbers.Add(Math.Round(p.x, 3));
                    numbers.Add(Math.Round(p.y, 3));
                    numbers.Add(Math.Round(p.z, 3));
                }
            }

        string path = Path.GetFullPath(Path.Combine(Application.dataPath, "../server/src/combat/map.json"));
        File.WriteAllText(path, JsonConvert.SerializeObject(numbers));
        Debug.Log($"[Map] {numbers.Count / 9} triangles -> {path}");
    }
}