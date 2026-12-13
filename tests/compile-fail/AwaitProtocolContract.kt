import AwaitProtocolContract.DependentReferenceConstraint
import AwaitProtocolContract.DifferentCompletion
import AwaitProtocolContract.IncompatibleClassConstraint
import AwaitProtocolContract.IncompatibleConstructorConstraint
import AwaitProtocolContract.IncompatibleInterfaceConstraint
import AwaitProtocolContract.ProtectedAwaitable
import AwaitProtocolContract.WrongReceiver

suspend fun protectedMember() = ProtectedAwaitable().await()
suspend fun wrongCompletion() = DifferentCompletion().await(captureContext = false)
suspend fun wrongReceiver() = WrongReceiver().await(captureContext = false)
suspend fun wrongClassConstraint() = IncompatibleClassConstraint().await(captureContext = false)
suspend fun wrongInterfaceConstraint() = IncompatibleInterfaceConstraint().await(captureContext = false)
suspend fun wrongConstructorConstraint() = IncompatibleConstructorConstraint().await(captureContext = false)
suspend fun boxingDoesNotProveReferenceConstraint() = DependentReferenceConstraint<Int, Any>().await(captureContext = false)
