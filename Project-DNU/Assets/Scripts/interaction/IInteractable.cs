
using UnityEngine;
using UnityEngine.InputSystem;

public interface IInteractable
{
    Transform InteractionPoint { get; }

    string GetInteractionPrompt();

    bool CanInteract(Transform player);

    void Interact(PlayerInput player);
}
