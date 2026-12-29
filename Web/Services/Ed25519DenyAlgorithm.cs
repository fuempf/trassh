using System.Text;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.IO;
using Buffer = Microsoft.DevTunnels.Ssh.Buffer;

namespace Web.Services;

/// <summary>
/// Deny-only <c>ssh-ed25519</c> public key algorithm.
/// </summary>
/// <remarks>
/// The Microsoft.DevTunnels.Ssh library has no Ed25519 support. Without an entry for
/// <c>ssh-ed25519</c> in the session configuration, a client that offers an ed25519 key
/// for public-key authentication (Windows OpenSSH does this by default) causes the
/// library to throw "PublicKeyAlgorithm not supported: ssh-ed25519" and disconnect the
/// session before password authentication is ever attempted.
/// <para/>
/// This stub makes the library parse and deny such requests gracefully: it can read and
/// write ed25519 public key blobs, but it never signs and every signature verification
/// fails, so all key-based logins are rejected with a normal authentication failure.
/// </remarks>
internal sealed class Ed25519DenyAlgorithm : PublicKeyAlgorithm
{
    public const string AlgorithmName = "ssh-ed25519";

    public Ed25519DenyAlgorithm()
        : base(AlgorithmName, AlgorithmName, "SHA-512")
    {
    }

    public override IKeyPair CreateKeyPair() => new DenyKeyPair();

    public override IKeyPair GenerateKeyPair(int? keySizeInBits = null) =>
        throw new NotSupportedException("The honeypot never generates ed25519 keys.");

    public override ISigner CreateSigner(IKeyPair keyPair) => new DenySignerVerifier();

    public override IVerifier CreateVerifier(IKeyPair keyPair) => new DenySignerVerifier();

    private sealed class DenyKeyPair : IKeyPair
    {
        private byte[] publicKey = Array.Empty<byte>();

        public string KeyAlgorithmName => AlgorithmName;

        public bool HasPrivateKey => false;

        public string? Comment { get; set; }

        public void SetPublicKeyBytes(Buffer keyBytes)
        {
            var reader = new SshDataReader(keyBytes);
            string algorithmName = reader.ReadString(Encoding.ASCII);
            if (algorithmName != AlgorithmName)
            {
                throw new ArgumentException($"Invalid ed25519 key algorithm: {algorithmName}");
            }

            publicKey = reader.ReadBinary().ToArray();
        }

        public Buffer GetPublicKeyBytes(string? algorithmName = null)
        {
            var writer = new SshDataWriter();
            writer.Write(algorithmName ?? AlgorithmName, Encoding.ASCII);
            writer.WriteBinary(publicKey);
            return writer.ToBuffer();
        }

        public void Dispose()
        {
        }
    }

    private sealed class DenySignerVerifier : ISigner, IVerifier
    {
        // Ed25519 signatures are 64 bytes.
        public int DigestLength => 64;

        public void Sign(Buffer data, Buffer signature) =>
            throw new NotSupportedException("The honeypot never signs with ed25519.");

        // Every signature fails verification => key-based logins are always denied.
        public bool Verify(Buffer data, Buffer signature) => false;

        public void Dispose()
        {
        }
    }
}
