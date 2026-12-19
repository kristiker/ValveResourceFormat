using System.Globalization;
using ValveResourceFormat.Renderer.Editor.Collision;
using ValveResourceFormat.Renderer.Entities;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Serialization.KeyValues;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Source 2 Viewer's details of physics: the collision group a physics node draws, and the physics of an entity's model,
/// as rows of a name, a value and an optional file to open.
/// </summary>
internal static class PhysicsDetails
{
    public static void AddNodeRows(List<(string Name, string Value, string? File)> rows, PhysSceneNode node, IReadOnlyDictionary<uint, string> surfacePropertyNames)
    {
        if (node.Name != null)
        {
            rows.Add(("Physics File", node.Name, node.Name));
        }

        rows.Add(("Collision", string.Join(", ", node.CollisionLabels), null));
        AddGroup(rows, node.Physics, node.CollisionAttributeIndex, surfacePropertyNames);
    }

    public static void AddEntityRows(List<(string Name, string Value, string? File)> rows, BaseModelEntity entity, PhysAggregateData physics, IReadOnlyDictionary<uint, string> surfacePropertyNames)
    {
        rows.Add(("Solid Type", entity.Solid.ToString(), null));

        var mass = 0f;

        foreach (var part in physics.Parts)
        {
            mass += part.Mass;
        }

        if (mass > 0f)
        {
            rows.Add(("Physics Mass", mass.ToString("G6", CultureInfo.InvariantCulture), null));
        }

        if (physics.Joints.Length > 0)
        {
            rows.Add(("Physics Joints", physics.Joints.Length.ToString(CultureInfo.InvariantCulture), null));
        }

        for (var i = 0; i < physics.CollisionAttributes.Count; i++)
        {
            AddGroup(rows, physics, i, surfacePropertyNames);
        }
    }

    private static void AddGroup(List<(string Name, string Value, string? File)> rows, PhysAggregateData physics, int attributeIndex, IReadOnlyDictionary<uint, string> surfacePropertyNames)
    {
        var attributes = physics.CollisionAttributes[attributeIndex];

        rows.Add(("Collision Group", attributes.GetStringProperty("m_CollisionGroupString") ?? string.Empty, null));
        AddTags(rows, "Interact As", PhysAggregateData.GetInteractAsTags(attributes));
        AddTags(rows, "Interact With", attributes.GetArray<string>("m_InteractWithStrings") ?? []);
        AddTags(rows, "Interact Exclude", attributes.GetArray<string>("m_InteractExcludeStrings") ?? []);

        var surfaceProperties = new HashSet<uint>();
        var surfaceHashes = physics.SurfacePropertyHashes;
        var spheres = 0;
        var capsules = 0;
        var hulls = 0;
        var meshes = 0;
        var meshTriangles = 0;

        foreach (var part in physics.Parts)
        {
            foreach (var sphere in part.Shape.GetAllSpheres())
            {
                if (sphere.CollisionAttributeIndex == attributeIndex)
                {
                    spheres++;
                    surfaceProperties.Add(surfaceHashes[sphere.SurfacePropertyIndex]);
                }
            }

            foreach (var capsule in part.Shape.GetAllCapsules())
            {
                if (capsule.CollisionAttributeIndex == attributeIndex)
                {
                    capsules++;
                    surfaceProperties.Add(surfaceHashes[capsule.SurfacePropertyIndex]);
                }
            }

            foreach (var hull in part.Shape.GetAllHulls())
            {
                if (hull.CollisionAttributeIndex == attributeIndex)
                {
                    hulls++;
                    surfaceProperties.Add(surfaceHashes[hull.SurfacePropertyIndex]);
                }
            }

            foreach (var mesh in part.Shape.GetAllMeshes())
            {
                if (mesh.CollisionAttributeIndex != attributeIndex)
                {
                    continue;
                }

                meshes++;
                meshTriangles += mesh.Shape.GetTriangles().Length;

                // Triangles can each name their own surface property
                var triangleMaterials = mesh.Shape.Materials;

                if (triangleMaterials.Length == 0)
                {
                    surfaceProperties.Add(surfaceHashes[mesh.SurfacePropertyIndex]);
                    continue;
                }

                foreach (var material in triangleMaterials)
                {
                    surfaceProperties.Add(surfaceHashes[material]);
                }
            }
        }

        var shapes = new List<string>();
        AddShapeCount(shapes, spheres, "sphere", "spheres");
        AddShapeCount(shapes, capsules, "capsule", "capsules");
        AddShapeCount(shapes, hulls, "hull", "hulls");
        AddShapeCount(shapes, meshes, "mesh", "meshes");
        AddShapeCount(shapes, meshTriangles, "mesh triangle", "mesh triangles");

        if (shapes.Count > 0)
        {
            rows.Add(("Shapes", string.Join(", ", shapes), null));
        }

        if (surfaceProperties.Count > 0)
        {
            var names = surfaceProperties.Select(hash => StringToken.GetBuiltInString(hash, surfacePropertyNames)).Order();
            rows.Add(("Surface Properties", string.Join(", ", names), null));
        }
    }

    private static void AddTags(List<(string Name, string Value, string? File)> rows, string name, string[] tags)
    {
        if (tags.Length > 0)
        {
            rows.Add((name, string.Join(", ", tags), null));
        }
    }

    private static void AddShapeCount(List<string> shapes, int count, string singular, string plural)
    {
        if (count == 0)
        {
            return;
        }

        var name = count == 1 ? singular : plural;
        shapes.Add(string.Create(CultureInfo.InvariantCulture, $"{count} {name}"));
    }
}
