using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The player's taxi, built in code by CityStreamer when the game starts: a rounded yellow body with round
/// wheel arches, a black stripe, glass cabin, bumpers, lights, a roof light bar with placeholder text blocks
/// (lit while the taxi is free), and four wheels that steer and spin. The shapes are in VehicleModels.Taxi.
/// Adds the Rigidbody, collider and CarController (which adds CrashFeedback and CarDamage).
/// Materials are tinted copies of one city material, so no extra shaders are needed in the build.
/// Traffic borrows some of them by part name ("Cabin", "FrontBumper", "Tire", "Headlight", "Taillight").
/// </summary>
public class PlayerCar : MonoBehaviour
{
    static readonly Color PaintColor = new(1f, 0.76f, 0.05f);
    static readonly Color DamagedPaintColor = new(0.52f, 0.41f, 0.14f);
    static readonly Color SignFree = new(1f, 0.97f, 0.8f), SignTaken = new(0.3f, 0.3f, 0.3f);

    /// <summary>The yellow paint, also used as the base for the pedestrians' materials.</summary>
    public Material Paint { get; private set; }

    struct PartRest
    {
        public Transform t;
        public Vector3 pos;
        public Quaternion rot;
    }

    Material sign, trimMat, headlightMat, taillightMat;
    readonly List<Material> ownedMaterials = new();
    readonly List<Mesh> ownedMeshes = new();

    PartRest frontBumper, rearBumper, frontNose, rearTail, cabin, lightBar;
    Renderer[] headlights = new Renderer[2];
    Renderer[] taillights = new Renderer[2];
    Material brakeMat;
    readonly bool[] taillightBroken = new bool[2];
    CarController controller;
    bool brakeShown;

    public static PlayerCar Create(Material lit)
    {
        var go = new GameObject("Player Car");
        go.SetActive(false);   // CarController's Awake needs the wheels, so they go in first
        var car = go.AddComponent<PlayerCar>();
        car.Build(lit);
        go.SetActive(true);
        return car;
    }

    void OnDestroy()
    {
        foreach (var m in ownedMaterials) Destroy(m);
        foreach (var m in ownedMeshes) Destroy(m);
    }

    /// <summary>The roof light bar is lit while the taxi is free.</summary>
    public void SetFree(bool free) => sign.SetColor("_BaseColor", free ? SignFree : SignTaken);

    /// <summary>Updates visible body wear, bent bumpers, crooked light bar and broken lights.</summary>
    public void ApplyDamageVisuals(float healthRatio, float front, float rear, float left, float right)
    {
        float dmg = 1f - Mathf.Clamp01(healthRatio);
        if (Paint != null)
            Paint.SetColor("_BaseColor", Color.Lerp(PaintColor, DamagedPaintColor, dmg * 0.75f));

        float f = Mathf.Clamp01(front);
        float r = Mathf.Clamp01(rear);
        float sideTilt = Mathf.Clamp(right - left, -1f, 1f);

        if (frontBumper.t != null)
        {
            frontBumper.t.localPosition = frontBumper.pos + new Vector3(sideTilt * 0.04f * f, -0.14f * f, -0.14f * f);
            frontBumper.t.localRotation = frontBumper.rot * Quaternion.Euler(10f * f, sideTilt * 6f * f, (sideTilt >= 0f ? 1f : -1f) * 8f * f);
        }
        if (frontNose.t != null)
        {
            frontNose.t.localPosition = frontNose.pos + new Vector3(0f, -0.04f * f, -0.08f * f);
            frontNose.t.localRotation = frontNose.rot * Quaternion.Euler(5f * f, 0f, sideTilt * 3f * f);
        }
        if (rearBumper.t != null)
        {
            rearBumper.t.localPosition = rearBumper.pos + new Vector3(sideTilt * 0.04f * r, -0.14f * r, 0.14f * r);
            rearBumper.t.localRotation = rearBumper.rot * Quaternion.Euler(-10f * r, -sideTilt * 6f * r, -(sideTilt >= 0f ? 1f : -1f) * 8f * r);
        }
        if (rearTail.t != null)
        {
            rearTail.t.localPosition = rearTail.pos + new Vector3(0f, -0.03f * r, 0.06f * r);
            rearTail.t.localRotation = rearTail.rot * Quaternion.Euler(-4f * r, 0f, -sideTilt * 2.5f * r);
        }
        if (cabin.t != null)
        {
            float side = Mathf.Clamp01(Mathf.Max(left, right));
            cabin.t.localRotation = cabin.rot * Quaternion.Euler((f - r) * 1.8f, 0f, sideTilt * 3f * side);
        }
        if (lightBar.t != null)
        {
            float knock = Mathf.Clamp01((dmg - 0.35f) / 0.65f);
            lightBar.t.localPosition = lightBar.pos + new Vector3(sideTilt * 0.05f * knock, -0.02f * knock, 0f);
            lightBar.t.localRotation = lightBar.rot * Quaternion.Euler(4f * knock, 12f * knock, sideTilt * 9f * knock);
        }

        // Knock out headlights / taillights as front and rear take hits.
        if (headlights[0] != null) headlights[0].sharedMaterial = (f > 0.35f && left >= right * 0.6f) || f > 0.7f ? trimMat : headlightMat;
        if (headlights[1] != null) headlights[1].sharedMaterial = (f > 0.35f && right >= left * 0.6f) || f > 0.7f ? trimMat : headlightMat;
        taillightBroken[0] = (r > 0.35f && left >= right * 0.6f) || r > 0.7f;
        taillightBroken[1] = (r > 0.35f && right >= left * 0.6f) || r > 0.7f;
        RefreshTaillights();
    }

    void Update()
    {
        if (controller == null) controller = GetComponent<CarController>();
        bool on = controller != null && controller.BrakeLit;
        if (on == brakeShown) return;
        brakeShown = on;
        RefreshTaillights();
    }

    void RefreshTaillights()
    {
        for (int i = 0; i < 2; i++)
        {
            if (taillights[i] == null) continue;
            taillights[i].sharedMaterial = taillightBroken[i] ? trimMat : brakeShown ? brakeMat : taillightMat;
            taillights[i].transform.localScale = new Vector3(1f, brakeShown ? 1.4f : 1f, 1f);   // taller when lit
        }
    }

    public void ResetDamageVisuals() => ApplyDamageVisuals(1f, 0f, 0f, 0f, 0f);

    void Build(Material lit)
    {
        Material M(Color c, float smoothness, string name)
        {
            var m = Shapes.Tinted(lit, c, smoothness, name);
            ownedMaterials.Add(m);
            return m;
        }
        Paint = M(PaintColor, 0.6f, "Taxi Paint");
        sign = M(SignFree, 0.5f, "Taxi Sign");
        var stripe = M(new Color(0.03f, 0.03f, 0.03f), 0.3f, "Taxi Stripe");
        var glass = M(new Color(0.1f, 0.12f, 0.15f), 0.9f, "Car Glass");
        trimMat = M(new Color(0.08f, 0.08f, 0.08f), 0.3f, "Car Trim");
        var tire = M(new Color(0.05f, 0.05f, 0.05f), 0.1f, "Car Tire");
        var rim = M(new Color(0.7f, 0.7f, 0.72f), 0.8f, "Car Rim");
        headlightMat = M(new Color(1f, 0.95f, 0.75f), 0.9f, "Car Headlight");
        taillightMat = M(new Color(0.45f, 0.02f, 0.02f), 0.9f, "Car Taillight");
        brakeMat = M(new Color(1f, 0.08f, 0.05f), 0.9f, "Car Brake Light");
        var byKind = new Dictionary<VehicleModels.TaxiMat, Material>
        {
            { VehicleModels.TaxiMat.Paint, Paint }, { VehicleModels.TaxiMat.Sign, sign },
            { VehicleModels.TaxiMat.Stripe, stripe }, { VehicleModels.TaxiMat.Glass, glass },
            { VehicleModels.TaxiMat.Trim, trimMat }, { VehicleModels.TaxiMat.Tire, tire },
            { VehicleModels.TaxiMat.Rim, rim }, { VehicleModels.TaxiMat.Headlight, headlightMat },
            { VehicleModels.TaxiMat.Taillight, taillightMat },
        };

        var body = new GameObject("Body").transform;
        body.SetParent(transform, false);
        var barRoot = new GameObject("LightBar").transform;
        barRoot.SetParent(body, false);
        barRoot.localPosition = VehicleModels.TaxiLightBar;
        lightBar = SaveRest(barRoot);

        // The shapes come from VehicleModels: a rounded hull in three pieces with round wheel arches (so the
        // tyres never clip the body, steering or bottomed out), a cabin that narrows to the roof, and the rest.
        int heads = 0, tails = 0;
        foreach (var part in VehicleModels.Taxi())
        {
            ownedMeshes.Add(part.mesh);
            var mats = new Material[part.materials.Length];
            for (int i = 0; i < mats.Length; i++) mats[i] = byKind[part.materials[i]];
            var go = AddMesh(part.name, part.parent == "LightBar" ? barRoot : body, part.mesh, mats);
            go.transform.localPosition = part.position;
            switch (part.name)
            {
                case "FrontNose": frontNose = SaveRest(go.transform); break;
                case "RearTail": rearTail = SaveRest(go.transform); break;
                case "Cabin": cabin = SaveRest(go.transform); break;
                case "FrontBumper": frontBumper = SaveRest(go.transform); break;
                case "RearBumper": rearBumper = SaveRest(go.transform); break;
                case "Headlight": headlights[heads++] = go.GetComponent<Renderer>(); break;
                case "Taillight": taillights[tails++] = go.GetComponent<Renderer>(); break;
            }
        }

        var col = gameObject.AddComponent<BoxCollider>();
        col.center = new Vector3(0f, 0.75f, 0f);
        col.size = new Vector3(1.9f, 0.65f, 4.2f);

        var rb = gameObject.AddComponent<Rigidbody>();
        rb.mass = 1200f;
        rb.angularDamping = 0.3f;

        var controller = gameObject.AddComponent<CarController>();
        var wheelsRoot = new GameObject("Wheels").transform;
        wheelsRoot.SetParent(transform, false);

        var anchors = new[]
        {
            (name: "FL", pos: new Vector3(-0.85f, 0.65f, 1.35f), front: true),
            (name: "FR", pos: new Vector3(0.85f, 0.65f, 1.35f), front: true),
            (name: "RL", pos: new Vector3(-0.85f, 0.65f, -1.35f), front: false),
            (name: "RR", pos: new Vector3(0.85f, 0.65f, -1.35f), front: false),
        };
        controller.wheels = new CarController.Wheel[anchors.Length];
        var wheelMesh = VehicleModels.TaxiWheel(controller.wheelRadius, 0.3f);
        ownedMeshes.Add(wheelMesh);
        var wheelMats = new[] { tire, rim };
        for (int i = 0; i < anchors.Length; i++)
        {
            var pivot = new GameObject("Wheel_" + anchors[i].name).transform;
            pivot.SetParent(wheelsRoot, false);
            pivot.localPosition = anchors[i].pos - Vector3.up * controller.restLength;

            // The wheel mesh has its axle along Y, like Unity's cylinder; the controller turns it on its side.
            var tireGo = AddMesh("Tire", pivot, wheelMesh, wheelMats);
            tireGo.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);

            controller.wheels[i] = new CarController.Wheel
            {
                pivot = pivot,
                mesh = tireGo.transform,
                localAnchor = anchors[i].pos,
                front = anchors[i].front,
            };
        }
    }

    static PartRest SaveRest(Transform t) => new() { t = t, pos = t.localPosition, rot = t.localRotation };

    static GameObject AddMesh(string name, Transform parent, Mesh mesh, Material[] mats)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterials = mats;
        return go;
    }
}
