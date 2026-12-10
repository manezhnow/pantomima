using Pantomima.Model;
using Pantomima.Protocol;

namespace Pantomima.Client;

/// Sees every call the client makes to the driver, for test reports (Allure steps), logs or timing.
/// Set it on <see cref="Desktop.Observer"/>. The client does not wait on it and does not catch what it
/// throws: an observer that throws fails the call.
public interface ICallObserver
{
    /// Called before the request is sent. <paramref name="target"/> is the locator's selector for the
    /// `locator.*` methods, else null. Return null to not follow this call.
    ICallScope? Started(MethodSpec method, object request, Selector? target);
}

/// One call in flight: exactly one of the two methods is called when it ends.
public interface ICallScope
{
    /// The reply arrived; <paramref name="result"/> has the method's result type.
    void Succeeded(object result);

    /// The call threw: a domain or protocol error, a broken connection or a cancellation. The client
    /// rethrows <paramref name="exception"/> after this.
    void Failed(Exception exception);
}
