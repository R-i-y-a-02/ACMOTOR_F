using UnityEngine;
using System.Collections.Generic;
using System.Linq;

// ================================================================
//  CWRUUIDisplay  —  Bearing Health Monitor HUD
//  Compatible: Unity 2019.4+ (including Unity 6), C# 7.3
//
//  LAYOUT
//  ┌──────────────────┬────────────────────┬───────────────────┐
//  │ LEFT  (w=370)    │  CENTRE (motor)    │ RIGHT  (w=400)    │
//  │ Simulation Ctrl  │                    │ Bearing Fault     │
//  │ (top, h=112)     │                    │ Detector panel    │
//  ├──────────────────┤                    ├───────────────────┤
//  │ Fault Event Log  │                    │ Confidence graph  │
//  │ (scrollable,     ├────────────────────┤ (h=160)           │
//  │  faults only,    │ Vibration RMS      ├───────────────────┤
//  │  fixed height)   │ chart (h=175)      │ Severity chart    │
//  └──────────────────┴────────────────────┴───────────────────┘
//
//  INSPECTOR: assign Detector + Simulator fields
//             (auto-found at runtime if left empty)
//
//  KEYS: [G] toggle graphs   [L] toggle fault log
// ================================================================
public class CWRUUIDisplay : MonoBehaviour
{
    [Header("References")]
    public CWRUFaultDetector    detector;
    public RealisticFaultSimulator simulator;  // drag same GameObject here

    [Header("Graph Settings")]
    public int   historyLength  = 120;
    public float updateInterval = 0.3f;

    // ── History buffers ──────────────────────────────────────
    private readonly Queue<float> _qN    = new Queue<float>();
    private readonly Queue<float> _qI    = new Queue<float>();
    private readonly Queue<float> _qB    = new Queue<float>();
    private readonly Queue<float> _qO    = new Queue<float>();
    private readonly Queue<float> _qRMS  = new Queue<float>();
    private readonly Queue<int>   _qFault = new Queue<int>();

    private float   _sampleTimer;
    private bool    _showGraphs = true;
    private bool    _showLog    = true;
    private Vector2 _logScroll;

    // ── Layout constants ─────────────────────────────────────
    private const float M       = 18f;    // outer margin
    private const float L_W     = 370f;   // left column width
    private const float R_W     = 400f;   // right column width
    private const float SIM_H   = 112f;   // simulation panel height
    private const float CHART_H = 175f;   // centre RMS chart height
    private const float ROW_H   = 18f;    // log row height

    // ── Styles ───────────────────────────────────────────────
    private GUIStyle _h1, _bold, _text, _tiny, _pill;
    private bool     _stylesReady;

    // ── Colour palette ───────────────────────────────────────
    private static readonly Color cAccent = new Color(0f,    0.72f, 1f);
    private static readonly Color cN      = new Color(0.22f, 0.90f, 0.42f);
    private static readonly Color cI      = new Color(1f,    0.84f, 0.08f);
    private static readonly Color cB      = new Color(0.72f, 0.22f, 1f);
    private static readonly Color cO      = new Color(1f,    0.22f, 0.18f);
    private static readonly Color cRMS    = new Color(0f,    0.82f, 1f);
    private static readonly Color cLow    = new Color(0.22f, 0.90f, 0.42f);
    private static readonly Color cMed    = new Color(1f,    0.84f, 0.08f);
    private static readonly Color cHigh   = new Color(1f,    0.48f, 0.04f);
    private static readonly Color cCrit   = new Color(1f,    0.12f, 0.12f);

    // ─────────────────────────────────────────────────────────
    void Start()
    {
        if (detector  == null) detector  = FindObjectOfType<CWRUFaultDetector>();
        if (simulator == null) simulator = FindObjectOfType<RealisticFaultSimulator>();

        for (int i = 0; i < historyLength; i++)
        {
            _qN.Enqueue(0f); _qI.Enqueue(0f); _qB.Enqueue(0f);
            _qO.Enqueue(0f); _qRMS.Enqueue(0f); _qFault.Enqueue(0);
        }
    }

    void Update()
    {
        if (detector == null) return;
        _sampleTimer += Time.deltaTime;
        if (_sampleTimer >= updateInterval) { _sampleTimer = 0f; SampleData(); }
        if (Input.GetKeyDown(KeyCode.G)) _showGraphs = !_showGraphs;
        if (Input.GetKeyDown(KeyCode.L)) _showLog    = !_showLog;
    }

    void SampleData()
    {
        float[] p = detector.GetPredictions();
        Enq(_qN, p[0]); Enq(_qI, p[1]); Enq(_qB, p[2]); Enq(_qO, p[3]);
        Enq(_qRMS, detector.currentRMS);
        int fi = (int)detector.currentFault;
        if (_qFault.Count >= historyLength) _qFault.Dequeue();
        _qFault.Enqueue(fi);
    }

    void Enq(Queue<float> q, float v)
    { q.Enqueue(v); if (q.Count > historyLength) q.Dequeue(); }

    // ─────────────────────────────────────────────────────────
    //  MASTER RENDER
    // ─────────────────────────────────────────────────────────
    void OnGUI()
    {
        InitStyles();
        float sw = Screen.width, sh = Screen.height;

        // ── LEFT column ──────────────────────────────────────
        // Simulation control always at top — never overlaps log
        DrawSimPanel(M, M, L_W, SIM_H);
        // Fault log fills remaining left height
        float logY = M + SIM_H + 6f;
        float logH = sh - logY - 22f;
        if (_showLog && detector != null)
            DrawFaultEventLog(M, logY, L_W, logH);

        // ── CENTRE bottom — RMS chart ─────────────────────────
        float cx = L_W + M + 18f;
        float cw = sw - L_W - R_W - M * 4f - 18f;
        if (cw > 120f)
            DrawCentreRMSChart(cx, sh - CHART_H - 22f, cw, CHART_H);

        // ── RIGHT column ──────────────────────────────────────
        float rx = sw - R_W - M;
        float ry = M;

        float detH = DrawDetectorPanel(rx, ry);
        ry += detH + 6f;

        if (_showGraphs)
        {
            DrawConfGraph(rx, ry, R_W, 160f);
            ry += 166f;
            float sevH = sh - ry - 22f;
            if (sevH > 60f)
                DrawSeverityChart(rx, ry, R_W, sevH);
        }

        // ── Hint bar ─────────────────────────────────────────
        GUI.color = new Color(0.42f, 0.44f, 0.52f);
        GUI.Label(new Rect(M, sh - 18f, sw - M * 2f, 16f),
            "[G] Graphs    [L] Fault Log    [SPACE] Pause    [R] Reset    [1-4] Manual Override",
            _tiny);
        GUI.color = Color.white;
    }

    // ─────────────────────────────────────────────────────────
    //  LEFT TOP — SIMULATION CONTROL
    // ─────────────────────────────────────────────────────────
    void DrawSimPanel(float px, float py, float pw, float ph)
    {
        Box(px, py, pw, ph);
        float x = px + 12f, y = py + 10f;

        GUI.Label(new Rect(x, y, 180f, 18f), "SIMULATION CONTROL", _h1);

        // Read running state DIRECTLY from the simulator's public property
        // (previously used detector.simulationTime > 0 which was always wrong)
        bool running = (simulator != null && simulator.IsRunning);
        DrawBadge(px + pw - 82f, y + 1f, 68f, 16f,
            running ? new Color(0.12f, 0.72f, 0.25f) : new Color(0.55f, 0.42f, 0f),
            running ? "RUNNING" : "PAUSED");
        y += 24f;

        if (detector != null)
        {
            float st = detector.simulationTime;
            int mn = Mathf.FloorToInt(st / 60f);
            int sc = Mathf.FloorToInt(st % 60f);
            GUI.Label(new Rect(x, y, pw - 24f, 16f),
                "Elapsed:   " + mn + ":" + sc.ToString("D2"), _text);
            y += 18f;

            string[] phaseNames  = { "Normal Operation", "Inner Race Fault", "Normal Operation",
                                     "Ball Fault", "Normal Operation", "Outer Race Fault", "Compound Fault" };
            Color[]  phaseColors = { cN, cI, cN, cB, cN, cO, cHigh };
            float[]  durations   = { 30f, 40f, 25f, 40f, 25f, 40f, 40f };

            int   pi = Mathf.Clamp(detector.currentPhase, 0, 6);
            Color pc = phaseColors[pi];

            GUI.color = pc;
            GUI.DrawTexture(new Rect(x, y + 4f, 8f, 8f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 12f, y, pw - 24f, 16f),
                "Phase " + (pi + 1) + "/7  —  " + phaseNames[pi], _bold);
            y += 20f;

            // Phase progress bar — use real PhaseTimer from simulator
            float phaseElapsed = (simulator != null) ? simulator.PhaseTimer : 0f;
            float progress     = Mathf.Clamp01(phaseElapsed / durations[pi]);

            float bw = pw - 24f;
            GUI.color = new Color(0.12f, 0.13f, 0.18f);
            GUI.DrawTexture(new Rect(x, y, bw, 9f), Texture2D.whiteTexture);
            GUI.color = new Color(pc.r, pc.g, pc.b, 0.82f);
            GUI.DrawTexture(new Rect(x, y, bw * progress, 9f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            y += 13f;

            GUI.color = new Color(0.52f, 0.56f, 0.64f);
            GUI.Label(new Rect(x, y, 110f, 13f),
                (progress * 100f).ToString("F0") + "% complete", _tiny);
            GUI.color = cAccent;
            GUI.Label(new Rect(x + 160f, y, pw - 24f - 160f, 13f),
                "Logged: " + Mathf.Max(0, detector.BlockCount - 1) + " events", _tiny);
            GUI.color = Color.white;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  LEFT BOTTOM — FAULT EVENT LOG  (faults only, scrollable)
    // ─────────────────────────────────────────────────────────
    void DrawFaultEventLog(float px, float py, float pw, float ph)
    {
        Box(px, py, pw, ph);
        float x = px + 12f, y = py + 10f;

        GUI.Label(new Rect(x, y, 200f, 18f), "FAULT EVENT LOG", _h1);
        bool valid = detector.IsChainValid;
        DrawBadge(px + pw - 106f, y + 1f, 92f, 16f,
            valid ? new Color(0.12f, 0.72f, 0.25f) : new Color(0.88f, 0.12f, 0.12f),
            valid ? "TAMPER-FREE" : "CHAIN ERROR");
        y += 22f;

        List<CWRUFaultDetector.Block> allBlocks = detector.GetRecentBlocks(300);
        int faultCount = 0;
        for (int b = 0; b < allBlocks.Count; b++)
            if (allBlocks[b].index > 0 && allBlocks[b].data.faultType != "Normal")
                faultCount++;

        GUI.color = new Color(0.46f, 0.52f, 0.60f);
        GUI.Label(new Rect(x, y, pw - 24f, 13f),
            "Cryptographically sealed  |  " + faultCount +
            " fault events  |  " + detector.BlockCount + " blocks", _tiny);
        GUI.color = Color.white;
        y += 16f;
        HLine(x, y, pw - 24f); y += 6f;

        // Column headers
        float col0 = x,       w0 = 26f;
        float col1 = x + 26f, w1 = 72f;
        float col2 = x + 98f, w2 = 36f;
        float col3 = x +134f, w3 = 46f;
        float col4 = x +180f, w4 = 44f;
        float col5 = x +224f, w5 = 54f;
        float col6 = x +278f, w6 = pw - 24f - 278f;

        GUI.color = cAccent;
        GUI.Label(new Rect(col0, y, w0, 14f), "#",      _tiny);
        GUI.Label(new Rect(col1, y, w1, 14f), "Type",   _tiny);
        GUI.Label(new Rect(col2, y, w2, 14f), "Conf",   _tiny);
        GUI.Label(new Rect(col3, y, w3, 14f), "Sev",    _tiny);
        GUI.Label(new Rect(col4, y, w4, 14f), "Sim-T",  _tiny);
        GUI.Label(new Rect(col5, y, w5, 14f), "Time",   _tiny);
        GUI.Label(new Rect(col6, y, w6, 14f), "Hash",   _tiny);
        GUI.color = Color.white;
        y += 15f;

        GUI.color = new Color(0f, 0.60f, 0.90f, 0.22f);
        GUI.DrawTexture(new Rect(x, y, pw - 24f, 1f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        y += 4f;

        // Build fault-only list
        List<CWRUFaultDetector.Block> faultBlocks = new List<CWRUFaultDetector.Block>();
        for (int b = 0; b < allBlocks.Count; b++)
        {
            CWRUFaultDetector.Block blk = allBlocks[b];
            if (blk.index > 0 && blk.data.faultType != "Normal")
                faultBlocks.Add(blk);
        }

        float listH    = ph - (y - py) - 8f;
        float contentH = faultBlocks.Count * ROW_H;

        _logScroll = GUI.BeginScrollView(
            new Rect(x, y, pw - 24f, listH),
            _logScroll,
            new Rect(0f, 0f, pw - 40f, Mathf.Max(contentH, listH)));

        Color[]  fc     = { cI, cB, cO };
        Color[]  sevCol = { cLow, cMed, cHigh, cCrit };
        string[] sevLbl = { "LOW", "MED", "HIGH", "CRIT" };

        for (int i = faultBlocks.Count - 1; i >= 0; i--)
        {
            CWRUFaultDetector.Block blk = faultBlocks[i];
            int   row = faultBlocks.Count - 1 - i;
            float by  = row * ROW_H;

            if (row % 2 == 0)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.025f);
                GUI.DrawTexture(new Rect(0f, by, pw - 40f, ROW_H), Texture2D.whiteTexture);
                GUI.color = Color.white;
            }

            int fi;
            switch (blk.data.faultType)
            {
                case "Ball":      fi = 1; break;
                case "OuterRace": fi = 2; break;
                default:          fi = 0; break;
            }
            int si;
            switch (blk.data.severity)
            {
                case "MEDIUM":   si = 1; break;
                case "HIGH":     si = 2; break;
                case "CRITICAL": si = 3; break;
                default:         si = 0; break;
            }

            // Severity accent bar on left edge
            GUI.color = new Color(sevCol[si].r, sevCol[si].g, sevCol[si].b, 0.65f);
            GUI.DrawTexture(new Rect(0f, by + 2f, 3f, ROW_H - 4f), Texture2D.whiteTexture);

            float rx0 = col0 - x;
            string shortHash = blk.hash.Length >= 8 ? blk.hash.Substring(0, 8) + ".." : blk.hash;
            string timeStr   = blk.data.realTimestamp.Length >= 19
                ? blk.data.realTimestamp.Substring(11, 8) : blk.data.realTimestamp;

            GUI.color = new Color(0.55f, 0.58f, 0.64f);
            GUI.Label(new Rect(rx0,         by, w0, ROW_H), "#" + blk.index, _tiny);
            GUI.color = fc[fi];
            GUI.Label(new Rect(rx0 + 26f,  by, w1, ROW_H), blk.data.faultType, _tiny);
            GUI.color = Color.white;
            GUI.Label(new Rect(rx0 + 98f,  by, w2, ROW_H),
                (blk.data.confidence * 100f).ToString("F0") + "%", _tiny);
            GUI.color = sevCol[si];
            GUI.Label(new Rect(rx0 + 134f, by, w3, ROW_H), sevLbl[si], _tiny);
            GUI.color = Color.white;
            GUI.Label(new Rect(rx0 + 180f, by, w4, ROW_H),
                blk.data.simulationTime.ToString("F1") + "s", _tiny);
            GUI.Label(new Rect(rx0 + 224f, by, w5, ROW_H), timeStr, _tiny);
            GUI.color = new Color(0.38f, 0.46f, 0.56f);
            GUI.Label(new Rect(rx0 + 278f, by, w6, ROW_H), shortHash, _tiny);
            GUI.color = Color.white;
        }
        GUI.EndScrollView();
    }

    // ─────────────────────────────────────────────────────────
    //  CENTRE BOTTOM — VIBRATION RMS CHART
    // ─────────────────────────────────────────────────────────
    void DrawCentreRMSChart(float px, float py, float pw, float ph)
    {
        Box(px, py, pw, ph);
        float x = px + 12f, y = py + 10f;
        GUI.Label(new Rect(x, y, 300f, 16f), "VIBRATION  RMS  (g)  —  Live Signal", _h1);
        y += 20f;

        float gx = px + 40f, gy = y, gw = pw - 52f, gh = ph - (y - py) - 14f;
        DrawGrid(gx, gy, gw, gh, 0f, 12f, false);

        float[] rmsArr = _qRMS.ToArray();
        if (rmsArr.Length > 1)
        {
            // Filled area under the line
            GUI.color = new Color(0f, 0.82f, 1f, 0.20f);
            for (int i = 0; i < rmsArr.Length; i++)
            {
                float fx = gx + (float)i / (rmsArr.Length - 1) * gw;
                float fy = gy + gh - Mathf.Clamp01(rmsArr[i] / 12f) * gh;
                GUI.DrawTexture(new Rect(fx, fy, gw / rmsArr.Length + 1f, gy + gh - fy),
                    Texture2D.whiteTexture);
            }
            GUI.color = Color.white;
            // Main line (3px thick)
            DrawLine(rmsArr, gx, gy, gw, gh, 0f, 12f, cRMS);
            // Shadow line for visual depth
            DrawLine(rmsArr, gx, gy + 1f, gw, gh, 0f, 12f,
                new Color(cRMS.r, cRMS.g, cRMS.b, 0.35f));
        }

        // Dashed fault threshold line at 2.5 g
        float thY = gy + gh - Mathf.Clamp01(2.5f / 12f) * gh;
        float cx2 = gx;
        GUI.color = new Color(1f, 0.55f, 0f, 0.55f);
        while (cx2 < gx + gw)
        {
            GUI.DrawTexture(new Rect(cx2, thY, Mathf.Min(10f, gx + gw - cx2), 1f),
                Texture2D.whiteTexture);
            cx2 += 16f;
        }
        GUI.color = new Color(1f, 0.55f, 0f, 0.80f);
        GUI.Label(new Rect(gx + 4f, thY - 14f, 90f, 13f), "fault threshold", _tiny);

        // Live value badge
        GUI.color = new Color(0f, 0.65f, 0.9f, 0.18f);
        GUI.DrawTexture(new Rect(px + pw - 100f, py + 8f, 88f, 20f), Texture2D.whiteTexture);
        GUI.color = cRMS;
        GUIStyle lbl = new GUIStyle(_bold);
        lbl.alignment = TextAnchor.MiddleCenter;
        GUI.Label(new Rect(px + pw - 100f, py + 8f, 88f, 20f),
            detector != null ? detector.currentRMS.ToString("F2") + " g" : "--", lbl);
        GUI.color = Color.white;
    }

    // ─────────────────────────────────────────────────────────
    //  RIGHT TOP — BEARING FAULT DETECTOR
    // ─────────────────────────────────────────────────────────
    float DrawDetectorPanel(float px, float py)
    {
        float ph = 275f;
        Box(px, py, R_W, ph);
        float x = px + 14f, y = py + 12f;

        GUI.Label(new Rect(x, y, 250f, 20f), "BEARING FAULT DETECTOR", _h1);
        bool valid = detector.IsChainValid;
        DrawBadge(px + R_W - 116f, y + 1f, 102f, 18f,
            valid ? new Color(0.12f, 0.75f, 0.25f) : new Color(0.88f, 0.12f, 0.12f),
            valid ? "CHAIN VERIFIED" : "CHAIN BROKEN");
        y += 24f;

        GUI.color = new Color(0.44f, 0.55f, 0.65f);
        GUI.Label(new Rect(x, y, R_W - 28f, 14f),
            "4-Class Bearing Health Classification  |  Hybrid Detection", _tiny);
        GUI.color = Color.white;
        y += 18f;
        HLine(x, y, R_W - 28f); y += 8f;

        // Fault status strip
        Color fc; string fl;
        switch (detector.currentFault)
        {
            case CWRUFaultDetector.FaultType.InnerRace: fc = cI; fl = "INNER RACE FAULT"; break;
            case CWRUFaultDetector.FaultType.Ball:      fc = cB; fl = "BALL FAULT";        break;
            case CWRUFaultDetector.FaultType.OuterRace: fc = cO; fl = "OUTER RACE FAULT";  break;
            default:                                    fc = cN; fl = "NORMAL OPERATION";  break;
        }
        GUI.color = new Color(fc.r, fc.g, fc.b, 0.15f);
        GUI.DrawTexture(new Rect(px, y - 2f, R_W, 34f), Texture2D.whiteTexture);
        GUI.color = fc;
        GUI.DrawTexture(new Rect(px, y - 2f, 4f, 34f), Texture2D.whiteTexture);
        GUIStyle big = new GUIStyle(_h1);
        big.fontSize = 18;
        big.normal.textColor = fc;
        GUI.Label(new Rect(x + 8f, y, R_W - 28f, 32f), fl, big);
        GUI.color = Color.white;
        y += 36f;

        GUI.Label(new Rect(x, y, 190f, 16f),
            "Confidence:   " + (detector.currentConfidence * 100f).ToString("F1") + "%", _text);
        GUI.Label(new Rect(x + 200f, y, 180f, 16f),
            "RMS:   " + detector.currentRMS.ToString("F2") + " g", _text);
        y += 20f;
        HLine(x, y, R_W - 28f); y += 8f;

        // Probability bars
        GUI.Label(new Rect(x, y, R_W - 28f, 14f), "Classification Probabilities", _bold);
        y += 16f;
        float[] probs = detector.GetPredictions();
        string[] lbls = { "Normal", "Inner Race", "Ball", "Outer Race" };
        Color[]  cols = { cN, cI, cB, cO };
        float lw = 78f, vw = 34f, bw = R_W - 28f - lw - vw - 6f;
        for (int i = 0; i < 4; i++)
        {
            GUI.Label(new Rect(x, y, lw, 14f), lbls[i], _tiny);
            GUI.color = new Color(0.13f, 0.14f, 0.19f);
            GUI.DrawTexture(new Rect(x + lw, y + 2f, bw, 10f), Texture2D.whiteTexture);
            GUI.color = new Color(cols[i].r, cols[i].g, cols[i].b, 0.88f);
            GUI.DrawTexture(new Rect(x + lw, y + 2f, bw * probs[i], 10f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(x + lw + bw + 4f, y, vw, 14f),
                (probs[i] * 100f).ToString("F0") + "%", _tiny);
            y += 16f;
        }
        y += 6f;
        HLine(x, y, R_W - 28f); y += 6f;

        GUI.Label(new Rect(x, y, 180f, 14f),
            "Fault Events Logged:   " + Mathf.Max(0, detector.BlockCount - 1), _tiny);
        if (detector.BlockCount > 1)
        {
            string lh  = detector.Chain[detector.BlockCount - 1].hash;
            string sh2 = lh.Length >= 14 ? lh.Substring(0, 14) + "..." : lh;
            GUI.color = new Color(0.38f, 0.48f, 0.58f);
            GUI.Label(new Rect(x + 195f, y, R_W - 28f - 195f, 14f), "Hash: " + sh2, _tiny);
            GUI.color = Color.white;
        }
        return ph;
    }

    // ─────────────────────────────────────────────────────────
    //  RIGHT MID — CLASSIFICATION CONFIDENCE GRAPH
    // ─────────────────────────────────────────────────────────
    void DrawConfGraph(float px, float py, float pw, float ph)
    {
        Box(px, py, pw, ph);
        float x = px + 12f, y = py + 9f;
        GUI.Label(new Rect(x, y, 220f, 14f), "CLASSIFICATION CONFIDENCE", _bold);

        string[] ln = { "Normal", "Inner", "Ball", "Outer" };
        Color[]  lc = { cN, cI, cB, cO };
        float lx = px + pw - 228f;
        for (int i = 0; i < 4; i++)
        {
            GUI.color = lc[i];
            GUI.DrawTexture(new Rect(lx, y + 4f, 9f, 6f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(lx + 11f, y, 44f, 13f), ln[i], _tiny);
            lx += 50f;
        }
        y += 18f;

        float gx = px + 36f, gy = y, gw = pw - 46f, gh = ph - (y - py) - 8f;
        DrawGrid(gx, gy, gw, gh, 0f, 1f, true);
        float[][] arrs = { _qN.ToArray(), _qI.ToArray(), _qB.ToArray(), _qO.ToArray() };
        for (int s = 0; s < 4; s++)
            DrawLine(arrs[s], gx, gy, gw, gh, 0f, 1f, lc[s]);
    }

    // ─────────────────────────────────────────────────────────
    //  RIGHT BOTTOM — FAULT SEVERITY DISTRIBUTION
    // ─────────────────────────────────────────────────────────
    void DrawSeverityChart(float px, float py, float pw, float ph)
    {
        Box(px, py, pw, ph);
        float x = px + 14f, y = py + 10f;
        GUI.Label(new Rect(x, y, pw - 28f, 14f), "FAULT SEVERITY DISTRIBUTION", _bold);
        y += 20f;

        int lo = 0, med = 0, hi = 0, crit = 0;
        List<CWRUFaultDetector.Block> blocks = detector.GetRecentBlocks(300);
        for (int b = 0; b < blocks.Count; b++)
        {
            CWRUFaultDetector.Block blk = blocks[b];
            if (blk.index == 0 || blk.data.faultType == "Normal") continue;
            switch (blk.data.severity)
            {
                case "LOW":      lo++;   break;
                case "MEDIUM":   med++;  break;
                case "HIGH":     hi++;   break;
                case "CRITICAL": crit++; break;
            }
        }
        int total = lo + med + hi + crit;

        string[] sLbl  = { "LOW", "MEDIUM", "HIGH", "CRITICAL" };
        Color[]  sCol  = { cLow, cMed, cHigh, cCrit };
        int[]    sVals = { lo, med, hi, crit };
        float bMaxW    = pw - 28f - 66f - 30f;
        float barH     = 16f;
        float barGap   = Mathf.Clamp((ph - (y - py) - 24f - 4f * barH) / 5f, 4f, 12f);

        for (int i = 0; i < 4; i++)
        {
            float frac = total > 0 ? (float)sVals[i] / total : 0f;
            GUI.Label(new Rect(x, y, 60f, barH + 2f), sLbl[i], _tiny);
            GUI.color = new Color(0.13f, 0.14f, 0.19f);
            GUI.DrawTexture(new Rect(x + 62f, y + 1f, bMaxW, barH), Texture2D.whiteTexture);
            GUI.color = sCol[i];
            GUI.DrawTexture(new Rect(x + 62f, y + 1f, bMaxW * frac, barH), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(x + 62f + bMaxW + 4f, y, 28f, barH + 2f),
                sVals[i].ToString(), _tiny);
            y += barH + barGap;
        }

        if (total > 0)
        {
            HLine(x, y + 2f, pw - 28f);
            GUI.color = new Color(0.46f, 0.50f, 0.58f);
            GUI.Label(new Rect(x, y + 6f, pw - 28f, 13f),
                "Total logged fault events:  " + total, _tiny);
            GUI.color = Color.white;
        }
    }

    // ─────────────────────────────────────────────────────────
    //  DRAWING HELPERS
    // ─────────────────────────────────────────────────────────
    void DrawGrid(float gx, float gy, float gw, float gh, float mn, float mx, bool pct)
    {
        for (int g = 0; g <= 4; g++)
        {
            float yy = gy + gh - (g / 4f) * gh;
            GUI.color = new Color(1f, 1f, 1f, 0.14f);
            GUI.DrawTexture(new Rect(gx, yy, gw, 1f), Texture2D.whiteTexture);
            GUI.color = new Color(0.65f, 0.70f, 0.78f);
            float v   = Mathf.Lerp(mn, mx, g / 4f);
            string lb = pct ? ((int)(v * 100)).ToString() + "%" : v.ToString("F0");
            GUI.Label(new Rect(gx - 36f, yy - 8f, 34f, 16f), lb, _tiny);
        }
        GUI.color = Color.white;
    }

    void DrawLine(float[] data, float gx, float gy, float gw, float gh,
                  float mn, float mx, Color col)
    {
        if (data.Length < 2) return;
        float range = mx - mn;
        if (range < 0.0001f) range = 1f;
        GUI.color = col;
        for (int i = 1; i < data.Length; i++)
        {
            float x0 = gx + (i - 1) / (float)(data.Length - 1) * gw;
            float x1 = gx + i       / (float)(data.Length - 1) * gw;
            float y0 = gy + gh - Mathf.Clamp01((data[i-1] - mn) / range) * gh;
            float y1 = gy + gh - Mathf.Clamp01((data[i]   - mn) / range) * gh;
            float dx = x1 - x0, dy = y1 - y0;
            float len = Mathf.Sqrt(dx * dx + dy * dy);
            if (len < 0.5f) continue;
            float     ang   = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            Vector2   pivot = new Vector2(x0, y0);
            Matrix4x4 mat   = GUI.matrix;
            GUIUtility.RotateAroundPivot(ang, pivot);
            GUI.DrawTexture(new Rect(x0, y0 - 1.5f, len, 3f), Texture2D.whiteTexture);
            GUI.matrix = mat;
        }
        GUI.color = Color.white;
    }

    void Box(float x, float y, float w, float h)
    {
        GUI.color = new Color(0.06f, 0.068f, 0.10f, 0.96f);
        GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        GUI.color = new Color(0f, 0.68f, 1f, 0.52f);
        GUI.DrawTexture(new Rect(x, y, w, 2f), Texture2D.whiteTexture);
        GUI.color = new Color(0f, 0.48f, 0.72f, 0.18f);
        GUI.DrawTexture(new Rect(x,         y + h - 1f, w,  1f), Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(x,         y,          1f, h),  Texture2D.whiteTexture);
        GUI.DrawTexture(new Rect(x + w - 1f, y,         1f, h),  Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    void HLine(float x, float y, float w)
    {
        GUI.color = new Color(0.28f, 0.32f, 0.42f);
        GUI.DrawTexture(new Rect(x, y, w, 1f), Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    void DrawBadge(float x, float y, float w, float h, Color col, string label)
    {
        GUI.color = col;
        GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
        GUI.color = Color.black;
        GUIStyle s = new GUIStyle(_tiny);
        s.alignment = TextAnchor.MiddleCenter;
        s.fontStyle = FontStyle.Bold;
        GUI.Label(new Rect(x, y, w, h), label, s);
        GUI.color = Color.white;
    }

    void InitStyles()
    {
        if (_stylesReady) return;
        _stylesReady = true;

        _h1 = new GUIStyle(GUI.skin.label);
        _h1.fontSize  = 13;
        _h1.fontStyle = FontStyle.Bold;
        _h1.normal.textColor = new Color(0.92f, 0.96f, 1f);

        _bold = new GUIStyle(GUI.skin.label);
        _bold.fontSize  = 12;
        _bold.fontStyle = FontStyle.Bold;
        _bold.normal.textColor = new Color(0.82f, 0.88f, 0.96f);

        _text = new GUIStyle(GUI.skin.label);
        _text.fontSize = 12;
        _text.normal.textColor = new Color(0.80f, 0.83f, 0.90f);

        _tiny = new GUIStyle(GUI.skin.label);
        _tiny.fontSize = 10;
        _tiny.normal.textColor = new Color(0.75f, 0.78f, 0.84f);

        _pill = new GUIStyle(GUI.skin.label);
        _pill.fontSize  = 9;
        _pill.fontStyle = FontStyle.Bold;
        _pill.alignment = TextAnchor.MiddleCenter;
        _pill.normal.textColor = Color.black;
    }
}