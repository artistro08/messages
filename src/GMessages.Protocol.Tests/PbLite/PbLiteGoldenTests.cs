using System.Text;
using System.Text.RegularExpressions;
using GMessages.Protocol.PbLite;
using GMessages.Protocol.Proto;
using Google.Protobuf;

namespace GMessages.Protocol.Tests.PbLite;

/// <summary>
/// Checks the PBLite serializer against the output and input of the Go pblite package.
/// </summary>
/// <remarks>
/// The encode cases are real gmproto messages. The PBLite string must be exactly the same, and the Go output must
/// decode back to an equal message. The decode cases are hand-written lenient inputs. The decoded message must be
/// equal to the Go result. See <see href="https://github.com/mautrix/go-util/tree/main/pblite"/>.
/// </remarks>
[TestClass]
public class PbLiteGoldenTests
{
    /// <summary>
    /// Gets the encode cases from <c>pblite.json</c>: the type, the binary protobuf and the Go PBLite text.
    /// </summary>
    public static IEnumerable<object[]> EncodeCases()
    {
        foreach (var testCase in Golden.Load("pblite").GetProperty("encode").EnumerateArray())
        {
            yield return [testCase.GetProperty("type").GetString()!, Golden.Hex(testCase.GetProperty("binaryHex")), testCase.GetProperty("pblite").GetString()!];
        }
    }

    /// <summary>
    /// Gets the decode cases from <c>pblite.json</c>: the type, the lenient input and the Go binary result.
    /// </summary>
    public static IEnumerable<object[]> DecodeCases()
    {
        foreach (var testCase in Golden.Load("pblite").GetProperty("decode").EnumerateArray())
        {
            yield return [testCase.GetProperty("type").GetString()!, testCase.GetProperty("input").GetString()!, Golden.Hex(testCase.GetProperty("binaryHex"))];
        }
    }

    /// <summary>
    /// Gets the parser for a proto full name used in <c>pblite.json</c>.
    /// </summary>
    /// <remarks>
    /// An explicit switch keeps the test safe for AOT. It fails clearly when the exporter adds a type.
    /// </remarks>
    private static MessageParser ParserFor(string type) => type switch
    {
        "authentication.AuthMessage"                => AuthMessage.Parser,
        "authentication.SignInGaiaRequest"          => SignInGaiaRequest.Parser,
        "authentication.RegisterRefreshRequest"     => RegisterRefreshRequest.Parser,
        "authentication.SignInGaiaResponse.Header"  => SignInGaiaResponse.Types.Header.Parser,
        "authentication.Device"                     => Device.Parser,
        "authentication.ConfigVersion"              => ConfigVersion.Parser,
        "rpc.OutgoingRPCMessage"                    => OutgoingRPCMessage.Parser,
        "client.AckMessageRequest"                  => AckMessageRequest.Parser,
        "client.ReceiveMessagesRequest"             => ReceiveMessagesRequest.Parser,
        "client.GetOrCreateConversationRequest"     => GetOrCreateConversationRequest.Parser,
        "client.UpdateConversationData"             => UpdateConversationData.Parser,
        "conversations.Conversation"                => Conversation.Parser,
        _                                           => throw new AssertFailedException("unknown type " + type),
    };

    /// <summary>
    /// Runs <see cref="PbLiteSerializer.Deserialize{T}"/> for a proto full name used in <c>pblite.json</c>.
    /// </summary>
    private static IMessage Decode(string type, byte[] json) => type switch
    {
        "authentication.AuthMessage"                => PbLiteSerializer.Deserialize<AuthMessage>(json),
        "authentication.SignInGaiaRequest"          => PbLiteSerializer.Deserialize<SignInGaiaRequest>(json),
        "authentication.RegisterRefreshRequest"     => PbLiteSerializer.Deserialize<RegisterRefreshRequest>(json),
        "authentication.SignInGaiaResponse.Header"  => PbLiteSerializer.Deserialize<SignInGaiaResponse.Types.Header>(json),
        "authentication.Device"                     => PbLiteSerializer.Deserialize<Device>(json),
        "authentication.ConfigVersion"              => PbLiteSerializer.Deserialize<ConfigVersion>(json),
        "rpc.OutgoingRPCMessage"                    => PbLiteSerializer.Deserialize<OutgoingRPCMessage>(json),
        "client.AckMessageRequest"                  => PbLiteSerializer.Deserialize<AckMessageRequest>(json),
        "client.ReceiveMessagesRequest"             => PbLiteSerializer.Deserialize<ReceiveMessagesRequest>(json),
        "client.GetOrCreateConversationRequest"     => PbLiteSerializer.Deserialize<GetOrCreateConversationRequest>(json),
        "client.UpdateConversationData"             => PbLiteSerializer.Deserialize<UpdateConversationData>(json),
        "conversations.Conversation"                => PbLiteSerializer.Deserialize<Conversation>(json),
        _                                           => throw new AssertFailedException("unknown type " + type),
    };

    /// <summary>
    /// A lost case must make the test fail. The exporter writes 15 encode cases and 10 decode cases.
    /// </summary>
    [TestMethod]
    public void GoldenFile_HasEveryCase()
    {
        Assert.AreEqual(15, EncodeCases().Count());
        Assert.AreEqual(10, DecodeCases().Count());
    }

    /// <summary>
    /// The serialized Go message gives exactly the Go PBLite text.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(EncodeCases))]
    public void Serialize_MatchesGoExactly(string type, byte[] binary, string expectedPbLite)
    {
        IMessage message = ParserFor(type).ParseFrom(binary);

        string actual = Encoding.UTF8.GetString(PbLiteSerializer.Serialize(message));

        // The field encryptionState = 39 of Conversation is C#-only, so C# writes more empty slots at the end than Go.
        // PBLite reads a missing slot at the end and an empty slot at the end the same way.
        if (type == "conversations.Conversation")
        {
            expectedPbLite = Regex.Replace(expectedPbLite, @"(,null)+\]$", "]");
            actual         = Regex.Replace(actual, @"(,null)+\]$", "]");
        }

        Assert.AreEqual(expectedPbLite, actual);
    }

    /// <summary>
    /// The deserialized Go PBLite text gives a message equal to the message that Go marshaled.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(EncodeCases))]
    public void Deserialize_GoOutput_EqualsBinaryMessage(string type, byte[] binary, string pblite)
    {
        IMessage expected = ParserFor(type).ParseFrom(binary);

        Assert.AreEqual(expected, Decode(type, Encoding.UTF8.GetBytes(pblite)));
    }

    /// <summary>
    /// Lenient inputs decode as in Go: strings as ints, a bool as 1, an override object, nulls, and short or long arrays.
    /// </summary>
    [TestMethod]
    [DynamicData(nameof(DecodeCases))]
    public void Deserialize_LenientInputs_MatchGo(string type, string input, byte[] expectedBinary)
    {
        IMessage expected = ParserFor(type).ParseFrom(expectedBinary);

        Assert.AreEqual(expected, Decode(type, Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>
    /// This test is C#-only. Doubles print as the Go json.Marshal prints them. No golden exists, because gmproto has no float fields.
    /// </summary>
    [TestMethod]
    [DataRow(0.5, "[0.5]")]
    [DataRow(100.0, "[100]")]
    [DataRow(-2.25, "[-2.25]")]
    [DataRow(123456789.5, "[123456789.5]")]
    [DataRow(1e20, "[100000000000000000000]")]
    [DataRow(1e21, "[1e+21]")]
    [DataRow(1.5e-7, "[1.5e-7]")]
    [DataRow(0.000001, "[0.000001]")]
    public void Serialize_Double_UsesGoNumberFormat(double value, string expected)
    {
        var message = new Google.Protobuf.WellKnownTypes.DoubleValue { Value = value };

        Assert.AreEqual(expected, Encoding.UTF8.GetString(PbLiteSerializer.Serialize(message)));
    }
}
