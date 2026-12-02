using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using GamePlayArchitecture;

// 继承底层基类管理输入，并挂载业务层的阵营接口
public class SoulPlayerController : AUnityController, IFactionMember
{
    // 实现接口：玩家生来就是 Player 阵营
    public EFaction FactionId { get; set; } = EFaction.Player;

    private readonly List<RaycastResult> _uiRaycastResults = new List<RaycastResult>();

    public override void Tick(float deltaTime)
    {
        CombatPawn pawn = ControlledPawn as CombatPawn;
        if (!isActiveAndEnabled || !IsTickEnabled || Time.timeScale == 0f || pawn == null || !pawn.CanAct)
        {
            if (pawn != null) pawn.Move(Vector3.zero, deltaTime);
            return;
        }

        base.Tick(deltaTime);
        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            ExecuteSoulTransfer();
        }
    }

    // 【多态的威力】：拦截基类的默认平移，把移动指令下达给有数值差异的 CombatPawn
    protected override void HandleMovement(Vector2 input, float deltaTime)
    {
        if (ControlledPawn is CombatPawn combatPawn)
        {
            Vector3 moveDir = Vector3.ClampMagnitude(new Vector3(input.x, 0f, input.y), 1f);
            combatPawn.Move(moveDir, deltaTime);
        }
    }

    public bool TrySoulTransfer(CombatPawn targetPawn)
    {
        CombatPawn currentPawn = ControlledPawn as CombatPawn;
        if (!isActiveAndEnabled || !IsTickEnabled || Time.timeScale == 0f ||
            currentPawn == null || currentPawn.Controller != this || !currentPawn.CanAct ||
            targetPawn == null || targetPawn == currentPawn || !targetPawn.CanAct ||
            !(targetPawn.Controller is IFactionMember targetSoul) || targetSoul.FactionId == FactionId)
        {
            return false;
        }

        Possess(targetPawn);
        if (ControlledPawn != targetPawn || targetPawn.Controller != this) return false;

        if (World.HasInstance && World.Instance.GameState is SurvivalGameState gameState)
        {
            gameState.AddScore(FactionId, 1);
        }
        return true;
    }

    private void ExecuteSoulTransfer()
    {
        Mouse mouse = Mouse.current;
        Camera sceneCamera = Camera.main;
        if (mouse == null || sceneCamera == null) return;

        Vector2 pointerPosition = mouse.position.ReadValue();
        if (IsPointerOverUI(pointerPosition)) return;

        Ray ray = sceneCamera.ScreenPointToRay(pointerPosition);
        if (Physics.Raycast(ray, out RaycastHit hit))
        {
            TrySoulTransfer(hit.collider.GetComponentInParent<CombatPawn>());
        }
    }

    private bool IsPointerOverUI(Vector2 pointerPosition)
    {
        var uiEventSystem = UnityEngine.EventSystems.EventSystem.current;
        if (uiEventSystem == null) return false;

        // Raycast this click's position; the UI module may not have updated yet.
        var pointerData = new PointerEventData(uiEventSystem) { position = pointerPosition };
        _uiRaycastResults.Clear();
        uiEventSystem.RaycastAll(pointerData, _uiRaycastResults);
        bool hitUI = false;
        foreach (RaycastResult result in _uiRaycastResults)
        {
            if (result.module is GraphicRaycaster)
            {
                hitUI = true;
                break;
            }
        }
        _uiRaycastResults.Clear();
        return hitUI;
    }
}