// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Sequencer.Execution;

/// <summary>
/// Codes des messages affichables. Chaque code a un gabarit dans <c>wwwroot/i18n/fr.json</c> et <c>en.json</c> ;
/// les arguments nommés remplissent les <c>{nom}</c> du gabarit.
/// </summary>
public static class MessageCodes
{
    // ---- équipement
    public const string EquipmentConnected = "msg.equipment.connected";          // {ok}
    public const string EquipmentPartial = "msg.equipment.partial";              // {ok} {failed}
    public const string EquipmentFailed = "msg.equipment.failed";                // {error}
    public const string IndiLost = "msg.indi.lost";                              // {error}
    public const string IndiDeviceMissing = "msg.indi.deviceMissing";
    public const string IndiDeviceMissingDriver = "msg.indi.deviceMissingDriver";

    // ---- monture, résolution, auto-GoTo
    public const string MountGoto = "msg.mount.goto";                            // {ra} {dec}
    public const string MountGotoDone = "msg.mount.gotoDone";
    public const string SolveRunning = "msg.solve.running";                      // {engine}
    public const string SolveSolved = "msg.solve.solved";                        // {ra} {dec} {scale} {seconds}
    public const string SolveFailed = "msg.solve.failed";                        // {error}
    public const string AutoGotoTarget = "msg.autogoto.target";                  // {ra} {dec}
    public const string AutoGotoIteration = "msg.autogoto.iteration";            // {i} {arcmin}
    public const string AutoGotoCentered = "msg.autogoto.centered";              // {arcmin} {i}
    public const string AutoGotoNotReached = "msg.autogoto.notReached";

    // ---- plans et séquence
    public const string PlanLoaded = "msg.plan.loaded";                          // {name} {count}
    public const string SequenceCompleted = "msg.sequence.completed";
    public const string SequenceCancelled = "msg.sequence.cancelled";
    public const string SequenceAborted = "msg.sequence.aborted";                // {error}
    public const string SequenceInvalid = "msg.sequence.invalid";                // {problems}
    public const string SequenceUnexpected = "msg.sequence.unexpected";          // {error}

    // ---- activité en cours (bandeau d'état)
    public const string ActivityPreview = "msg.activity.preview";                // {seconds} {role}
    public const string ActivitySolve = "msg.activity.solve";                    // {role}
    public const string ActivityAutoGoto = "msg.activity.autogoto";

    // ---- erreurs renvoyées à l'utilisateur
    public const string ErrorEquipmentLocked = "msg.error.equipmentLocked";
    public const string ErrorIndiUnreachable = "msg.error.indiUnreachable";      // {host} {port} {error}
    public const string ErrorBusy = "msg.error.busy";
    public const string ErrorBusyPreview = "msg.error.busyPreview";
    public const string ErrorBusyGoto = "msg.error.busyGoto";
    public const string ErrorBusySolve = "msg.error.busySolve";
    public const string ErrorNoCamera = "msg.error.noCamera";                    // {role}
    public const string ErrorNoMount = "msg.error.noMount";
    public const string ErrorNoFilterWheel = "msg.error.noFilterWheel";
    public const string ErrorNoFocuser = "msg.error.noFocuser";
    public const string ErrorNoFlatPanel = "msg.error.noFlatPanel";
    public const string ErrorNoGuider = "msg.error.noGuider";
    public const string ErrorNoSolver = "msg.error.noSolver";
    public const string ErrorUnknownCommand = "msg.error.unknownCommand";        // {command}
    public const string ErrorPlanNotFound = "msg.error.planNotFound";
    public const string ErrorPlanNoTarget = "msg.error.planNoTarget";
    public const string ErrorSequenceLocked = "msg.error.sequenceLocked";
    public const string ErrorAlreadyRunning = "msg.error.alreadyRunning";
    public const string ErrorAutoGotoSolveFailed = "msg.error.autogotoSolveFailed"; // {error}
    public const string ErrorInvalidJson = "msg.error.invalidJson";              // {error}
    public const string ErrorEmptyBody = "msg.error.emptyBody";
    public const string ErrorUnknownLanguage = "msg.error.unknownLanguage";    // {language}

    // ---- éléments de séquence
    public const string ItemAttempt = "msg.item.attempt";                        // {attempt} {attempts}
    public const string ItemAttemptFailed = "msg.item.attemptFailed";            // {attempt} {attempts} {error}
    public const string ItemCancelled = "msg.item.cancelled";
    public const string ItemFailed = "msg.item.failed";                          // {error}
    public const string ItemExposing = "msg.item.exposing";                      // {i} {count} {seconds}
    public const string ItemSaved = "msg.item.saved";                            // {i} {count} {path}
    public const string ItemArrived = "msg.item.arrived";                        // {target}
    public const string ItemCooling = "msg.item.cooling";                        // {current} {target}
    public const string ItemWaitUntil = "msg.item.waitUntil";                    // {time}
    public const string ItemWaitAltitude = "msg.item.waitAltitude";              // {target} {alt} {min}
    public const string ItemSolved = "msg.item.solved";                          // {ra} {dec} {scale}
    public const string ItemCenterIteration = "msg.item.centerIteration";        // {i} {arcmin}
    public const string ItemGuiding = "msg.item.guiding";
    public const string ItemCalibrating = "msg.item.calibrating";
    public const string ItemDither = "msg.item.dither";                          // {pixels}
}
