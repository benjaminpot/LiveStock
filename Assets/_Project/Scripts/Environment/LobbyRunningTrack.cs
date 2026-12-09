using System.Collections.Generic;
using UnityEngine;

[ExecuteAlways]
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public sealed class LobbyRunningTrack : MonoBehaviour
{
    private const float StraightHalfLength = 6f;
    private const float TurnRadius = 3.25f;
    private const float HalfTrackWidth = 1.5f;
    private const int TurnSegments = 24;

    private Mesh mesh;

    private void OnEnable()
    {
        var vertices = new List<Vector3>();
        var track = new List<int>();
        var markings = new List<int>();

        AddLoop(vertices, track, -HalfTrackWidth, HalfTrackWidth, 0f);
        AddLoop(vertices, markings, -1.47f, -1.38f, .002f);
        AddLoop(vertices, markings, -.035f, .035f, .002f);
        AddLoop(vertices, markings, 1.38f, 1.47f, .002f);

        const int columns = 12;
        const float cell = HalfTrackWidth * 2f / columns;
        for (int row = 0; row < 2; row++)
        {
            float x = (row - 1) * cell;
            for (int column = row; column < columns; column += 2)
            {
                float z = TurnRadius - HalfTrackWidth + column * cell;
                AddQuad(vertices, markings, new Vector3(x, .004f, z),
                    new Vector3(x, .004f, z + cell),
                    new Vector3(x + cell, .004f, z + cell),
                    new Vector3(x + cell, .004f, z));
            }
        }

        mesh = new Mesh { name = "Lobby Running Track", hideFlags = HideFlags.HideAndDontSave };
        mesh.SetVertices(vertices);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(track, 0);
        mesh.SetTriangles(markings, 1);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        GetComponent<MeshFilter>().sharedMesh = mesh;
    }

    private void OnDisable()
    {
        if (mesh == null) return;
        GetComponent<MeshFilter>().sharedMesh = null;
        if (Application.IsPlaying(gameObject)) Destroy(mesh);
        else DestroyImmediate(mesh);
        mesh = null;
    }

    private static void AddLoop(List<Vector3> vertices, List<int> triangles, float inner, float outer, float height)
    {
        const int pointsPerTurn = TurnSegments + 1;
        const int points = pointsPerTurn * 2;
        for (int i = 0; i < points; i++)
        {
            int next = (i + 1) % points;
            AddQuad(vertices, triangles, Point(i, inner, height), Point(next, inner, height),
                Point(next, outer, height), Point(i, outer, height));
        }
    }

    private static Vector3 Point(int point, float offset, float height)
    {
        bool left = point > TurnSegments;
        int segment = left ? point - TurnSegments - 1 : point;
        float angle = Mathf.PI * (segment / (float)TurnSegments - .5f + (left ? 1f : 0f));
        float radius = TurnRadius + offset;
        return new Vector3((left ? -StraightHalfLength : StraightHalfLength) + Mathf.Cos(angle) * radius,
            height, Mathf.Sin(angle) * radius);
    }

    private static void AddQuad(List<Vector3> vertices, List<int> triangles,
        Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        int i = vertices.Count;
        vertices.Add(a);
        vertices.Add(b);
        vertices.Add(c);
        vertices.Add(d);
        triangles.Add(i);
        triangles.Add(i + 1);
        triangles.Add(i + 2);
        triangles.Add(i);
        triangles.Add(i + 2);
        triangles.Add(i + 3);
    }
}
