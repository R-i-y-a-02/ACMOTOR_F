using UnityEngine;

// ================================================================
//  RealisticFaultSimulator
//  Signal generation + simulation phase management
//
//  Compatible: Unity 2019.4+ (including Unity 6), C# 7.3
//
//  NOTE: This script has NO OnGUI.
//  The Simulation Control HUD is drawn by CWRUUIDisplay using
//  the public properties IsRunning and PhaseTimer exposed here.
//
//  KEYS (Play mode):
//    SPACE  = start / pause
//    R      = reset to beginning
// ================================================================
public class RealisticFaultSimulator : MonoBehaviour
{
    [Header("Components")]
    [Tooltip("Drag the GameObject that has CWRUFaultDetector here")]
    public CWRUFaultDetector detector;

    [Header("Settings")]
    public float simulationSpeed  = 2.0f;
    public bool  autoStart        = true;
    public float analysisInterval = 0.3f;

    // ── Bearing characteristic frequencies ───────────────────
    private const float ROTATION_FREQ  = 29.95f;
    private const float BPFO           = 107.91f;
    private const float BPFI           = 162.19f;
    private const float BSF            = 71.86f;
    private const int   SAMPLING_RATE  = 12000;
    private const int   SEGMENT_LENGTH = 2048;

    // ── Simulation phases ────────────────────────────────────
    private enum Phase
    { Normal1, InnerRace, Normal2, Ball, Normal3, OuterRace, Multiple, Complete }

    private Phase currentPhase   = Phase.Normal1;
    private float phaseTimer     = 0f;
    private float simulationTime = 0f;
    private float analysisTimer  = 0f;
    private float timeOffset     = 0f;
    private bool  isRunning      = false;

    // ── Public read-only properties for CWRUUIDisplay ────────
    // IsRunning  → used for RUNNING / PAUSED badge
    // PhaseTimer → used for phase progress bar
    public bool  IsRunning  { get { return isRunning; } }
    public float PhaseTimer { get { return phaseTimer; } }

    // Phase durations (simulation seconds, before speed multiplier)
    private readonly float[] phaseDurations = new float[]
    { 30f, 40f, 25f, 40f, 25f, 40f, 40f };

    private readonly string[] phaseNames = new string[]
    {
        "Normal Operation",
        "Inner Race Fault",
        "Normal Operation",
        "Ball Fault",
        "Normal Operation",
        "Outer Race Fault",
        "Compound Fault"
    };

    // ── Unity lifecycle ──────────────────────────────────────
    void Start()
    {
        if (detector == null) detector = GetComponent<CWRUFaultDetector>();
        if (detector == null)
        {
            Debug.LogError("[Simulator] CWRUFaultDetector not assigned. Drag it in the Inspector.");
            return;
        }
        Debug.Log("[Simulator] Ready.   SPACE = start/pause   R = reset");
        if (autoStart) { isRunning = true; Debug.Log("[Simulator] Auto-started."); }
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Space)) { isRunning = !isRunning; }
        if (Input.GetKeyDown(KeyCode.R))     { ResetSimulation(); }
        if (!isRunning || detector == null)  return;

        float dt = Time.deltaTime * simulationSpeed;
        simulationTime += dt;
        phaseTimer     += dt;
        timeOffset     += dt;
        analysisTimer  += dt;

        // Expose current timing state to the detector so blockchain
        // timestamps and the UI progress bar are always accurate
        detector.simulationTime = simulationTime;
        detector.currentPhase   = (int)currentPhase;

        if (currentPhase != Phase.Complete &&
            phaseTimer >= phaseDurations[(int)currentPhase])
            AdvancePhase();

        if (analysisTimer >= analysisInterval)
        {
            analysisTimer = 0f;
            detector.AnalyzeSignal(GenerateSignal());
        }
    }

    void AdvancePhase()
    {
        if (currentPhase == Phase.Complete) return;
        currentPhase = (Phase)((int)currentPhase + 1);
        phaseTimer   = 0f;
        if (currentPhase != Phase.Complete)
            Debug.Log("[Simulator] Phase " + ((int)currentPhase + 1) + "/7  —  " +
                      phaseNames[(int)currentPhase]);
        else
            Debug.Log("[Simulator] All phases complete.");
    }

    void ResetSimulation()
    {
        currentPhase   = Phase.Normal1;
        phaseTimer     = 0f;
        simulationTime = 0f;
        analysisTimer  = 0f;
        timeOffset     = 0f;
        isRunning      = false;
        if (detector != null)
        {
            detector.simulationTime = 0f;
            detector.currentPhase   = 0;
        }
        Debug.Log("[Simulator] Reset.");
    }

    // ── Signal generation ────────────────────────────────────
    float[] GenerateSignal()
    {
        float[] signal = new float[SEGMENT_LENGTH];
        float dt = 1f / SAMPLING_RATE;
        for (int i = 0; i < SEGMENT_LENGTH; i++)
        {
            float t = timeOffset + i * dt;
            switch (currentPhase)
            {
                case Phase.Normal1:
                case Phase.Normal2:
                case Phase.Normal3:   signal[i] = NormalSignal(t);   break;
                case Phase.InnerRace: signal[i] = InnerRaceFault(t); break;
                case Phase.Ball:      signal[i] = BallFault(t);      break;
                case Phase.OuterRace: signal[i] = OuterRaceFault(t); break;
                case Phase.Multiple:  signal[i] = CompoundFault(t);  break;
                default:              signal[i] = 0f;                break;
            }
        }
        return signal;
    }

    float NormalSignal(float t)
    {
        return Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t) * 0.5f
             + Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * 2f * t) * 0.03f
             + Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * 3f * t) * 0.01f
             + Random.Range(-0.05f, 0.05f);
    }

    float InnerRaceFault(float t)
    {
        float mod     = 1.0f + 0.5f * Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t);
        float inner   = (Mathf.Sin(2f * Mathf.PI * BPFI * t) * 5.0f
                       + Mathf.Sin(2f * Mathf.PI * BPFI * 2f * t) * 2.0f
                       + Mathf.Sin(2f * Mathf.PI * BPFI * 3f * t) * 1.0f) * mod;
        float impulse = (Mathf.Sin(2f * Mathf.PI * BPFI * t) > 0.9f && Random.value > 0.5f)
                        ? Random.Range(3.0f, 6.0f) : 0f;
        return Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t) * 0.1f
             + inner + impulse + Random.Range(-1.0f, 1.0f);
    }

    float BallFault(float t)
    {
        float cage    = ROTATION_FREQ * 0.4f;
        float mod1    = 1.0f + 0.4f * Mathf.Sin(2f * Mathf.PI * cage * t);
        float mod2    = 1.0f + 0.3f * Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t);
        float ball    = (Mathf.Sin(2f * Mathf.PI * BSF * t) * 4.5f
                       + Mathf.Sin(2f * Mathf.PI * BSF * 2f * t) * 1.8f
                       + Mathf.Sin(2f * Mathf.PI * BSF * 3f * t) * 0.8f) * mod1 * mod2;
        float impulse = (Mathf.Sin(2f * Mathf.PI * BSF * t) > 0.85f && Random.value > 0.6f)
                        ? Random.Range(2.5f, 5.0f) : 0f;
        return Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t) * 0.1f
             + ball + impulse + Random.Range(-0.8f, 0.8f) * mod1;
    }

    float OuterRaceFault(float t)
    {
        float outer   = Mathf.Sin(2f * Mathf.PI * BPFO * t) * 6.0f
                      + Mathf.Sin(2f * Mathf.PI * BPFO * 2f * t) * 2.5f
                      + Mathf.Sin(2f * Mathf.PI * BPFO * 3f * t) * 1.2f
                      + Mathf.Sin(2f * Mathf.PI * BPFO * 4f * t) * 0.6f;
        float impulse = (Mathf.Sin(2f * Mathf.PI * BPFO * t) > 0.8f && Random.value > 0.4f)
                        ? Random.Range(4.0f, 7.0f) : 0f;
        return Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t) * 0.1f
             + outer + impulse + Random.Range(-1.2f, 1.2f);
    }

    float CompoundFault(float t)
    {
        float sig     = Mathf.Sin(2f * Mathf.PI * BPFI * t) * 3.0f
                      + Mathf.Sin(2f * Mathf.PI * BPFO * t) * 5.0f
                      + Mathf.Sin(2f * Mathf.PI * BSF  * t) * 2.5f
                      + Mathf.Sin(2f * Mathf.PI * BPFI * 2f * t) * 1.2f
                      + Mathf.Sin(2f * Mathf.PI * BPFO * 2f * t) * 2.0f
                      + Mathf.Sin(2f * Mathf.PI * BSF  * 2f * t) * 1.0f;
        float impulse = Random.value < 0.4f ? Random.Range(4.0f, 8.0f) : 0f;
        return Mathf.Sin(2f * Mathf.PI * ROTATION_FREQ * t) * 0.05f
             + sig + impulse + Random.Range(-1.5f, 1.5f);
    }
}