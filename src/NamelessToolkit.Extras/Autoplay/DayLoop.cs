using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace NamelessToolkit.Extras.Autoplay
{
    /// <summary>
    /// Plays the shop day the way the player does, one step at a time, through the same calls the game's own
    /// buttons make: open the shutter, ring the bell for the next customer, read through their lines, trade with
    /// them (Trader: lay items out, haggle, buy or sell), send the customer on, close up when the queue is empty,
    /// sleep, and start the next morning.
    ///
    /// Dialogue answers and the game's choice windows go to the AI (DecisionPoints). Trades follow the
    /// "Trade decisions" setting (Trader). Arrests and anything the AI left to the player make autoplay wait
    /// until the player has dealt with it. Shootouts and the magnifier follow the "Shootouts and the magnifier"
    /// setting: "Pause for me" waits for the player, "Mod aims and inspects" hands them to AugWatch.
    /// </summary>
    internal static class DayLoop
    {
        private const float StepSeconds = 0.6f;     // one action per step, so the player can follow
        private const float ReadSeconds = 1.4f;     // how long a finished line stays before autoplay moves on
        private const float StuckSeconds = 30f;     // a customer who stays this long with nothing to do is sent on

        private static float nextStep;
        private static Dialogue lastLine;
        private static float lineSince;
        private static string waitingFor;           // what autoplay is waiting on, shown once
        private static bool endDayPressed;

        private sealed class Visit
        {
            public bool Inspected, Scanned, ShotChecked;
            public float Since;
            public int Steps;
        }
        private static StoreClientInstance visitClient;
        private static Visit visit;

        // The magnifier or shotgun autoplay itself raised (as opposed to the player).
        private static bool ourMagnifier, magnifierClosing, ourGun, shotFired;
        private static float magnifierSince, gunSince;
        private const float LookSeconds = 2.5f;     // how long autoplay holds the magnifier on a customer
        private const float AimSeconds = 1.5f;      // how long autoplay aims before it fires

        private static bool Running => DecisionPoints.Active && ToolkitApi.InRun;

        internal static void Tick()
        {
            if (!Running) { waitingFor = null; return; }
            if (Time.unscaledTime < nextStep) return;
            nextStep = Time.unscaledTime + StepSeconds;
            try { Step(); }
            catch (Exception e)
            {
                ExtrasEntry.Log?.Warning("Autoplay step failed: " + e.Message);
                nextStep = Time.unscaledTime + 3f;
            }
        }

        private static void Wait(string why)
        {
            if (why == waitingFor) return;
            waitingFor = why;
            if (why != null) Say(why);
        }

        private static void Say(string text)
        {
            ExtrasEntry.Log?.Log("Autoplay: " + text);
            ExtrasEntry.Agent?.Transcript("Autoplay: " + text);
        }

        private static void Step()
        {
            var ps = PlayerStore.Instance;
            var ui = StoreUIManager.Instance;
            var dlg = DialogUIManager.Instance;
            var entry = EmporiumEntry.Instance;
            if (ps == null || ui == null || dlg == null || entry == null) return;

            if (GameOverUIManager.Instance != null && GameOverUIManager.Instance.IsShowing) { Wait("The run has ended, so autoplay stopped."); return; }

            // Shootouts and the magnifier: the player's, unless the setting hands them to autoplay.
            bool mod = AugWatch.ModMode;
            float now = Time.unscaledTime;
            if (ui.isShootingMode)
            {
                if (mod && ourGun) { Aim(ui, now); return; }
                Wait("The shotgun is up. It's yours; autoplay carries on once you lower it.");
                return;
            }
            if (ourGun && !shotFired && now - gunSince < 3f) return; // the shotgun is still coming up
            ourGun = false;
            bool fight = ps.isHandlingShootout || ui.isShot;
            if (fight && !mod) { Wait("A shootout started. It's yours; autoplay carries on once it's over."); return; }
            if (ps.isClientBeingArrested) { Wait(null); return; }
            if (ui.isMagnifyingMode)
            {
                if (mod && ourMagnifier)
                {
                    if (!magnifierClosing && now - magnifierSince >= LookSeconds) { magnifierClosing = true; ui.ExitMagnifyingMode(); }
                    return;
                }
                Wait("Autoplay waits while the magnifier is open.");
                return;
            }
            if (ourMagnifier && !magnifierClosing && now - magnifierSince < 2f) return; // the magnifier is still opening
            ourMagnifier = false; magnifierClosing = false;

            // A choice is waiting: the AI is answering it, or it was left to the player.
            if (ExtrasEntry.Agent != null && ExtrasEntry.Agent.Deciding > 0) return;
            if (dlg.IsChoice()) { Wait("A dialogue choice is waiting for you."); return; }
            if (entry.choices != null && entry.choices.Count > 0) { Wait("A choice window is waiting for you."); return; }
            if (DialoguePhoneUIManager.Instance != null && DialoguePhoneUIManager.Instance.currentDialog != null)
            {
                if (DialoguePhoneUIManager.Instance.IsChoice()) { Wait("A phone choice is waiting for you."); return; }
                DialoguePhoneUIManager.Instance.OnAdvancePressed();
                return;
            }
            waitingFor = null;

            // Read through dialogue at a readable pace.
            Dialogue line = dlg.GetCurrentDialog();
            if (line != null)
            {
                if (!ReferenceEquals(line, lastLine)) { lastLine = line; lineSince = Time.unscaledTime; return; }
                if (Time.unscaledTime - lineSince >= ReadSeconds) { dlg.OnAdvancePressed(); lineSince = Time.unscaledTime; }
                return;
            }
            lastLine = null;
            if (fight) return; // the guards are dealing with it; nothing else to do until they leave

            // Morning report, end-of-day screen.
            var sod = StartOfDayUIManager.Instance;
            if (sod != null && sod.UIPanel != null && sod.UIPanel.activeSelf) { sod.OnStartDayButtonClicked(); endDayPressed = false; return; }
            var eod = EndOfDayUIManager.Instance;
            if (eod != null && eod.IsOpen)
            {
                if (!endDayPressed) { endDayPressed = true; eod.OnEndDayButtonClick(); Say("Went to sleep."); }
                return;
            }

            switch (ps.storeState)
            {
                case PlayerStore.StoreState.MORNING:
                    if (ps.lockShutterButtonFlag > 0) return;
                    StoreShutterButton.Instance?.OnClick();
                    Say("Opened the shop.");
                    return;

                case PlayerStore.StoreState.OPEN:
                    if (ps.currentClientInstance != null) { HandleClient(ps, entry); return; }
                    visitClient = null; visit = null;
                    if (ps.CanNextClient())
                    {
                        if (ps.lockNextBellFlag > 0) return;
                        ps.TryCallNextClient();
                        return;
                    }
                    if (ps.storeClientManager.clientStack.Count == 0 && ps.CanEndDay() && ps.lockShutterButtonFlag == 0)
                    {
                        StoreShutterButton.Instance?.OnClick();
                        Say("No more customers today, so autoplay closed the shop.");
                    }
                    return;

                case PlayerStore.StoreState.CLOSED:
                    if (ps.playerLocation != PlayerStore.PlayerLocation.IN_STORE) return;
                    if (MapUIManager.Instance != null && (MapUIManager.Instance.IsOutside || MapUIManager.Instance.IsInTransit)) return;
                    var bed = UnityEngine.Object.FindObjectOfType<StoreBedroll>();
                    if (bed != null) bed.OnClick();
                    return;
            }
        }

        // ---------------- Customers ----------------

        private static void HandleClient(PlayerStore ps, EmporiumEntry entry)
        {
            StoreClient c = ps.currentClientInstance.GetClientBlueprint();
            if (c == null) return;
            if (!ReferenceEquals(visitClient, ps.currentClientInstance))
            {
                visitClient = ps.currentClientInstance;
                visit = new Visit { Since = Time.unscaledTime };
            }
            visit.Steps++;
            if (!c.isIntroduced && Time.unscaledTime - visit.Since < StuckSeconds) return; // still talking
            if (NegociationUIManager.IsTradeLocked()) return;

            if (AugWatch.ModMode && Inspect(c)) return;

            if (Trader.Step(ps, entry, c)) return;

            // Nothing left to do with this customer: send them on, like ringing the bell.
            if (ps.lockNextBellFlag > 0) return;
            if (ps.IsClientDimissable()) ps.TryPlayerDismissCurrentClient();
            else if (Time.unscaledTime - visit.Since > StuckSeconds) Wait("This customer can't be sent away. Autoplay waits for you to finish with them.");
        }

        /// <summary>
        /// "Mod aims and inspects": one look through the magnifier, one press of the aug scanner if the player
        /// has one ready, then the shotgun if a sign a player could see shows the customer is an aug.
        /// Returns true when it did something this step.
        /// </summary>
        private static bool Inspect(StoreClient c)
        {
            if (c.isSecurity || !AugWatch.AugsPossible()) return false;
            var ui = StoreUIManager.Instance;
            if (!visit.Inspected)
            {
                visit.Inspected = true;
                var glass = UnityEngine.Object.FindObjectOfType<StoreMagnifyingGlass>();
                if (glass == null || glass.CanEnterMode())
                {
                    ourMagnifier = true; magnifierClosing = false; magnifierSince = Time.unscaledTime;
                    ui.EnterMagnifyingMode();
                    return true;
                }
            }
            if (!visit.Scanned)
            {
                visit.Scanned = true;
                if (AugWatch.TryScan(c)) { Say("Checked this customer with your aug scanner."); return true; }
            }
            if (!visit.ShotChecked)
            {
                visit.ShotChecked = true;
                string sign = AugWatch.VisibleSign(c);
                if (sign == null) return false;
                var gun = AugWatch.FindShotgun();
                if (gun == null) { Say("This customer looks like an aug (" + sign + "), but the shotgun can't be used on them right now."); return false; }
                ourGun = true; shotFired = false; gunSince = Time.unscaledTime;
                gun.OnClick();
                Say("This customer looks like an aug: " + sign + ". Raising the shotgun.");
                return true;
            }
            return false;
        }

        private static void Aim(StoreUIManager ui, float now)
        {
            if (shotFired) return; // the game lowers the shotgun itself after the shot
            if (now - gunSince > 12f) { ui.ExitShootingMode(); ourGun = false; Say("Couldn't get a clear shot, so autoplay lowered the shotgun."); return; }
            if (now - gunSince < AimSeconds || !ui.CanShoot()) return;
            shotFired = true;
            ui.Shoot();
            Say("Fired.");
        }
    }
}
