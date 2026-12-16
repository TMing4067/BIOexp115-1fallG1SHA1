using UnityEngine;

namespace EcgUnityBridge
{
    // Optional example only. For an existing target, connect its own public method
    // to EcgUdpReceiver's On Heartbeat event instead of adding this script.
    // Apply this to a dedicated visual child so parent movement/aiming is preserved.
    public sealed class HeartbeatTargetImpulse : MonoBehaviour
    {
        [SerializeField] private EcgUdpReceiver receiver;
        [SerializeField] private Transform visualChild;
        [SerializeField, Min(0)] private float amplitude = 0.03f;
        [SerializeField, Min(0.01f)] private float decaySeconds = 0.12f;
        [SerializeField, Min(0)] private float oscillationHz = 18f;
        private Vector3 rest;
        private Vector2 direction;
        private float elapsed = 100;
        private bool hasRest;

        private void OnEnable()
        {
            if (visualChild != null)
            {
                rest = visualChild.localPosition;
                hasRest = true;
            }
            if (receiver != null) receiver.Heartbeat += OnBeat;
        }

        private void OnBeat(EcgPacket packet) { TriggerHeartbeat(); }

        public void TriggerHeartbeat()
        {
            elapsed = 0;
            direction = Random.insideUnitCircle.normalized;
        }

        private void LateUpdate()
        {
            if (!hasRest || visualChild == null) return;
            elapsed += Time.unscaledDeltaTime;
            float decay = Mathf.Max(0.01f, decaySeconds);
            if (elapsed > decay * 6)
            {
                visualChild.localPosition = rest;
                return;
            }
            float impulse = amplitude * Mathf.Exp(-elapsed / decay)
                            * Mathf.Sin(2 * Mathf.PI * oscillationHz * elapsed);
            visualChild.localPosition = rest + new Vector3(direction.x, direction.y, 0) * impulse;
        }

        private void OnDisable()
        {
            if (receiver != null) receiver.Heartbeat -= OnBeat;
            if (hasRest && visualChild != null) visualChild.localPosition = rest;
            elapsed = 100;
        }
    }
}
