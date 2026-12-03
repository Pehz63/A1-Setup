using UnityEngine;

/// <summary>
/// Calls BeginListening/StopListening on the talking dog when the right index trigger is pressed/released.
/// Reads the right controller directly. The dog's methods ignore repeat calls, so it can coexist with
/// the Controller Buttons Mapper entries.
/// </summary>
public class A5TriggerInput : MonoBehaviour
{
    [SerializeField] private A5TalkingDog talkingDog; // defaults to the A5TalkingDog on this GameObject

    [SerializeField] private OVRInput.Button button = OVRInput.Button.PrimaryIndexTrigger;
    [SerializeField] private OVRInput.Controller controller = OVRInput.Controller.RTouch;

    void Awake()
    {
        if (talkingDog == null)
            talkingDog = GetComponent<A5TalkingDog>();
    }

    void Update()
    {
        if (talkingDog == null) return;

        if (OVRInput.GetDown(button, controller))
            talkingDog.BeginListening();

        if (OVRInput.GetUp(button, controller))
            talkingDog.StopListening();
    }
}
