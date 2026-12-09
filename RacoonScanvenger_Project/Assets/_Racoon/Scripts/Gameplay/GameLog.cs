using System.Diagnostics;

namespace Racoon
{
    /// <summary>
    /// Mensajes de depuración del gameplay. Solo existen en el editor y en las builds de desarrollo: en la build final
    /// el compilador quita las llamadas (y el texto que se monta para ellas), así no se llena el log ni se gasta CPU.
    /// Los avisos y errores (Debug.LogWarning / LogError) siguen saliendo siempre.
    /// </summary>
    public static class GameLog
    {
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void Log(object message) => UnityEngine.Debug.Log(message);

        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD")]
        public static void Log(object message, UnityEngine.Object context) => UnityEngine.Debug.Log(message, context);
    }
}
