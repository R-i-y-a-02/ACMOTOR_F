using UnityEngine;
using System.Collections.Generic;

// ================================================================
//  MotorColorController
//
//  SETUP (do this ONCE, not every play):
//  1. In Hierarchy right-click acmotorfinal
//     -> Prefab -> Unpack Completely
//  2. Add THIS script to the unpacked acmotorfinal GameObject
//  3. The Motor Object field auto-fills (uses same GameObject)
//  4. Press Play
//
//  This script is called by CWRUFaultDetector to change colour.
//  It creates fresh materials from scratch — ignores the old
//  broken MotorColor material entirely.
// ================================================================
public class MotorColorController : MonoBehaviour
{
    [Header("Leave empty — auto uses this GameObject")]
    public GameObject motorObject;

    [Header("Colours")]
    public Color normalColor    = Color.green;
    public Color innerRaceColor = Color.yellow;
    public Color ballColor      = Color.magenta;
    public Color outerRaceColor = Color.red;

    // Created fresh at Start — one per renderer
    private Renderer[]  _renderers;
    private Material[]  _freshMats;
    private bool        _ready = false;

    // ── Public API called by CWRUFaultDetector ────────────────
    public void SetNormal()    { SetAll(normalColor);    }
    public void SetInnerRace() { SetAll(innerRaceColor); }
    public void SetBall()      { SetAll(ballColor);      }
    public void SetOuterRace() { SetAll(outerRaceColor); }

    public void SetFault(int faultIndex)
    {
        switch (faultIndex)
        {
            case 1:  SetAll(innerRaceColor); break;
            case 2:  SetAll(ballColor);      break;
            case 3:  SetAll(outerRaceColor); break;
            default: SetAll(normalColor);    break;
        }
    }

    void Awake()
    {
        if (motorObject == null) motorObject = gameObject;
    }

    void Start()
    {
        BuildFreshMaterials();

        // Test: set green immediately
        SetAll(normalColor);
        Debug.Log("[MotorColor] Ready. Green applied. Press 1/2/3/4 to test.");
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Alpha1)) { SetAll(normalColor);    Debug.Log("[MotorColor] GREEN");   }
        if (Input.GetKeyDown(KeyCode.Alpha2)) { SetAll(innerRaceColor); Debug.Log("[MotorColor] YELLOW");  }
        if (Input.GetKeyDown(KeyCode.Alpha3)) { SetAll(ballColor);      Debug.Log("[MotorColor] MAGENTA"); }
        if (Input.GetKeyDown(KeyCode.Alpha4)) { SetAll(outerRaceColor); Debug.Log("[MotorColor] RED");     }
    }

    void BuildFreshMaterials()
    {
        _renderers = motorObject.GetComponentsInChildren<Renderer>(true);
        _freshMats = new Material[_renderers.Length];

        // Find best shader
        Shader sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        if (sh == null) sh = Shader.Find("Sprites/Default");
        if (sh == null)
        {
            Debug.LogError("[MotorColor] No shader found!");
            return;
        }
        Debug.Log("[MotorColor] Using shader: " + sh.name);

        for (int i = 0; i < _renderers.Length; i++)
        {
            Renderer r = _renderers[i];
            if (r == null) continue;

            // Brand new material — not a clone of the broken one
            Material m = new Material(sh);
            m.name = "FaultMat_" + i;

            // No texture — pure colour
            if (m.HasProperty("_BaseMap"))  m.SetTexture("_BaseMap",  null);
            if (m.HasProperty("_MainTex"))  m.SetTexture("_MainTex",  null);

            // Start white
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", Color.white);
            if (m.HasProperty("_Color"))     m.SetColor("_Color",     Color.white);

            // Low metallic so colour is vivid
            if (m.HasProperty("_Metallic"))   m.SetFloat("_Metallic",   0f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.3f);

            // Emission off
            m.DisableKeyword("_EMISSION");
            if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);

            // Assign to renderer
            r.sharedMaterial = m;
            _freshMats[i]    = m;
        }

        _ready = true;
        Debug.Log("[MotorColor] Built " + _freshMats.Length + " fresh materials.");
    }

    void SetAll(Color c)
    {
        if (!_ready || _freshMats == null) return;

        bool isNormal = (c == normalColor);
        Color emit    = isNormal ? Color.black : new Color(c.r * 0.6f, c.g * 0.6f, c.b * 0.6f);

        for (int i = 0; i < _freshMats.Length; i++)
        {
            Material m = _freshMats[i];
            if (m == null) continue;

            if      (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            else if (m.HasProperty("_Color"))     m.SetColor("_Color",     c);

            if (isNormal)
            {
                m.DisableKeyword("_EMISSION");
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", Color.black);
            }
            else
            {
                m.EnableKeyword("_EMISSION");
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", emit);
            }
        }
    }
}