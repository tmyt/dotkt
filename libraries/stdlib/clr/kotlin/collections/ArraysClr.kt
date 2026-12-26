/*
 * Copyright 2010-2022 JetBrains s.r.o. and Kotlin Programming Language contributors.
 * Use of this source code is governed by the Apache 2.0 license that can be found in the license/LICENSE.txt file.
 */

@file:Suppress("ACTUAL_WITHOUT_EXPECT", "NO_ACTUAL_FOR_EXPECT", "UNCHECKED_CAST", "NOTHING_TO_INLINE", "NO_ACTUAL_CLASS_MEMBER_FOR_EXPECTED_CLASS")

package kotlin.collections

// A member cannot satisfy an explicit import alias. Keep the four public
// extension entry points; the upstream members own their implementation.
@SinceKotlin("1.3")
@ExperimentalUnsignedTypes
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
public fun UIntArray.isEmpty(): Boolean = this.isEmpty()

@SinceKotlin("1.3")
@ExperimentalUnsignedTypes
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
public fun ULongArray.isEmpty(): Boolean = this.isEmpty()

@SinceKotlin("1.3")
@ExperimentalUnsignedTypes
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
public fun UByteArray.isEmpty(): Boolean = this.isEmpty()

@SinceKotlin("1.3")
@ExperimentalUnsignedTypes
@Suppress("EXTENSION_SHADOWED_BY_MEMBER")
public fun UShortArray.isEmpty(): Boolean = this.isEmpty()

/**
 * Returns the array if it's not `null`, or an empty array otherwise.
 * @sample samples.collections.Arrays.Usage.arrayOrEmpty
 */
public actual inline fun <reified T> Array<out T>?.orEmpty(): Array<out T> = this ?: emptyArray<T>()

/**
 * Returns a *typed* array containing all the elements of this collection.
 *
 * Allocates an array of runtime type `T` having its size equal to the size of this collection
 * and populates the array with the elements of this collection.
 * @sample samples.collections.Collections.Collections.collectionToTypedArray
 */
public actual inline fun <reified T> Collection<T>.toTypedArray(): Array<T> {
    // Unlike arrayOfNulls<T>, this keeps non-nullable CLR value components native.
    val result = dotktNewTypedArray<T>(size)
    var index = 0
    for (element in this) result[index++] = element
    return result
}

/** Internal unsafe construction of array based on reference array type */
// Preserve the supplied array's actual CLR component, including value types,
// when the shared collection helper needs a larger destination.
@kotlin.clr.ClrIntrinsic("GetType")                                     // object.GetType() -> the receiver's runtime array Type
private fun Any.arrClrGetType(): Any = TODO("clr binding should be implemented")

@kotlin.clr.ClrIntrinsic("System.Array.CreateInstanceFromArrayType")    // (Type arrayType, int length) -> Array; receiver(arrayType) -> arg0
private fun Any.arrClrCreateArrayLike(length: Int): Any = TODO("clr binding should be implemented")

internal actual fun <T> arrayOfNulls(reference: Array<T>, size: Int): Array<T> {
    val result = (reference as Any).arrClrGetType().arrClrCreateArrayLike(size) as Array<T>
    DotKt.Runtime.CompilerServices.prepareKotlinArrayCopy(result, reference)
    return result
}
