using HmacManager.Components;

namespace HmacManager.Exceptions;

/// <summary>
/// A class representing an exception that occurs due to signing issues.
/// </summary>
public class HmacSigningException : Exception
{
    /// <summary>
    /// An instance of <see cref="HmacResult"/> representing the signing attempt.
    /// </summary> 
    public readonly HmacResult Result;

    /// <summary>
    /// Creates an instance of <see cref="HmacSigningException"/>.
    /// </summary>
    /// <param name="result">A <see cref="HmacResult"/> representing the signing attempt.</param> 
    /// <param name="message">An optional error message.</param>
    public HmacSigningException(HmacResult result, string? message = null) 
        : base(message ?? "The hmac signing result indicated an error.")
    {
        Result = result;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="HmacSigningException"/> class with what caused the failure.
    /// </summary>
    /// <param name="result">The <see cref="HmacResult"/> associated with the signing failure.</param>
    /// <param name="innerException">The exception that signing failed with.</param>
    // The cause's message is left out of this one because it can contain the signing content.
    internal HmacSigningException(HmacResult result, Exception innerException)
        : base("The request could not be signed. See the inner exception for the cause.", innerException)
    {
        Result = result;
    }
}