using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Paddings;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Utilities;

namespace Archer.Extension.SecurityHelper
{
    /// <summary>
    /// keyConn: 加密金鑰, ivConn: 初始向量 <br />
    /// keyData: 加密金鑰, ivData: 初始向量 <br />
    /// <br />
    /// 加密格式：<br />
    /// v1（EncryptConn / EncryptData）：Rijndael-256 CBC + 固定初始向量，相同明文永遠得到相同密文，可用於資料庫相等比對 <br />
    /// v2（EncryptConnV2 / EncryptDataV2）：AES-256-GCM + 每次隨機 nonce，可偵測竄改，相同明文每次得到不同密文 <br />
    /// DecryptConn / DecryptData 會依密文前綴自動判斷格式，兩種格式都能解密
    /// </summary>
    public class SecurityHelper
    {
        /// <summary>
        /// v2 密文的前綴
        /// </summary>
        public const string V2Prefix = "v2:";

        /// <summary>
        /// HashPassword 預設的 PBKDF2 迭代次數（依 OWASP 對 PBKDF2-HMAC-SHA256 的建議值）
        /// </summary>
        public const int DefaultPasswordIterations = 600000;

        // Rijndael 256-bit 區塊所需的初始向量長度（bytes）
        private const int IvLength = 32;

        private const int V2KeyLength = 32;
        private const int V2NonceLength = 12;
        private const int V2TagBits = 128;
        private const int LookupKeyLength = 32;
        private const int PasswordSaltLength = 16;
        private const int PasswordHashLength = 32;
        private const string PasswordHashScheme = "pbkdf2-sha256";

        private static readonly byte[] V2AssociatedData = Encoding.ASCII.GetBytes("Archer.Extension.SecurityHelper/v2");

        private readonly byte[] _keyConn;
        private readonly byte[] _ivConn;
        private readonly byte[] _keyData;
        private readonly byte[] _ivData;
        private readonly byte[] _v2KeyConn;
        private readonly byte[] _v2KeyData;
        private readonly byte[] _lookupKey;

        /// <summary>
        /// keyConn: 加密金鑰, ivConn: 初始向量 <br />
        /// keyData: 加密金鑰, ivData: 初始向量 <br />
        /// v2 格式與 ComputeLookupHash 使用的金鑰都由 keyConn / keyData 衍生（HKDF-SHA256），不需要額外設定
        /// </summary>
        /// <param name="keyConn"></param>
        /// <param name="ivConn"></param>
        /// <param name="keyData"></param>
        /// <param name="ivData"></param>
        public SecurityHelper(string keyConn, string ivConn, string keyData, string ivData)
        {
            _keyConn = Encoding.Unicode.GetBytes(keyConn);
            _ivConn = NormalizeIv(Encoding.Unicode.GetBytes(ivConn));
            _keyData = Encoding.Unicode.GetBytes(keyData);
            _ivData = NormalizeIv(Encoding.Unicode.GetBytes(ivData));

            _v2KeyConn = DeriveKey(_keyConn, "conn-encryption", V2KeyLength);
            _v2KeyData = DeriveKey(_keyData, "data-encryption", V2KeyLength);
            _lookupKey = DeriveKey(_keyData, "data-lookup", LookupKeyLength);
        }

        /// <summary>
        /// 以 v1 格式加密連線字串（相同明文永遠得到相同密文）
        /// </summary>
        public string EncryptConn(string data) => EncryptV1(data, _keyConn, _ivConn);

        /// <summary>
        /// 解密連線字串，v1、v2 格式皆可。解密失敗時原樣回傳輸入值
        /// </summary>
        public string DecryptConn(string data) => DecryptOrPassThrough(data, _keyConn, _ivConn, _v2KeyConn);

        /// <summary>
        /// 以 v1 格式加密資料（相同明文永遠得到相同密文，可用於資料庫相等比對）
        /// </summary>
        public string EncryptData(string data) => EncryptV1(data, _keyData, _ivData);

        /// <summary>
        /// 解密資料，v1、v2 格式皆可。解密失敗時原樣回傳輸入值
        /// </summary>
        public string DecryptData(string data) => DecryptOrPassThrough(data, _keyData, _ivData, _v2KeyData);

        /// <summary>
        /// 以 v2 格式（AES-256-GCM）加密連線字串。每次加密結果都不同，DecryptConn 可直接解密
        /// </summary>
        /// <param name="data">明文</param>
        /// <returns>"v2:" 開頭的密文</returns>
        public string EncryptConnV2(string data) => EncryptV2(data, _v2KeyConn);

        /// <summary>
        /// 以 v2 格式（AES-256-GCM）加密資料。每次加密結果都不同，因此不可再用密文做相等比對；
        /// 需要查詢的欄位請另外存一欄 ComputeLookupHash 的結果。DecryptData 可直接解密
        /// </summary>
        /// <param name="data">明文</param>
        /// <returns>"v2:" 開頭的密文</returns>
        public string EncryptDataV2(string data) => EncryptV2(data, _v2KeyData);

        /// <summary>
        /// 解密連線字串，v1、v2 格式皆可。失敗時回傳 false，而不是原樣回傳輸入值 <br />
        /// v2 可偵測金鑰錯誤與資料竄改；v1 沒有完整性驗證，金鑰錯誤時仍有極低機率回傳亂碼
        /// </summary>
        /// <param name="data">密文</param>
        /// <param name="plainText">解密結果，失敗時為 null</param>
        /// <returns>是否解密成功</returns>
        public bool TryDecryptConn(string data, out string plainText) => TryDecrypt(data, _keyConn, _ivConn, _v2KeyConn, out plainText);

        /// <summary>
        /// 解密資料，v1、v2 格式皆可。失敗時回傳 false，而不是原樣回傳輸入值 <br />
        /// v2 可偵測金鑰錯誤與資料竄改；v1 沒有完整性驗證，金鑰錯誤時仍有極低機率回傳亂碼
        /// </summary>
        /// <param name="data">密文</param>
        /// <param name="plainText">解密結果，失敗時為 null</param>
        /// <returns>是否解密成功</returns>
        public bool TryDecryptData(string data, out string plainText) => TryDecrypt(data, _keyData, _ivData, _v2KeyData, out plainText);

        /// <summary>
        /// 計算查詢用雜湊（HMAC-SHA256，金鑰由 keyData 衍生）。相同輸入永遠得到相同結果 <br />
        /// 用途：欄位改用 EncryptDataV2 後，另存一欄此雜湊，查詢時以 WHERE 雜湊欄位 = @hash 取代密文比對
        /// </summary>
        /// <param name="value">要查詢的明文</param>
        /// <returns>Base64 字串</returns>
        public string ComputeLookupHash(string value)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            using (HMACSHA256 hmac = new HMACSHA256(_lookupKey))
            {
                return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(value)));
            }
        }

        /// <summary>
        /// 以 PBKDF2-HMAC-SHA256 + 隨機 salt 雜湊密碼，用於儲存新密碼
        /// </summary>
        /// <param name="password">密碼明文</param>
        /// <param name="iterations">迭代次數，預設為 DefaultPasswordIterations</param>
        /// <returns>格式為 "pbkdf2-sha256$迭代次數$salt$hash" 的字串（salt 與 hash 為 Base64）</returns>
        public string HashPassword(string password, int iterations = DefaultPasswordIterations)
        {
            if (password == null)
            {
                throw new ArgumentNullException(nameof(password));
            }

            if (iterations < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(iterations));
            }

            byte[] salt = GenerateRandomBytes(PasswordSaltLength);
            byte[] hash = Pbkdf2Sha256(password, salt, iterations, PasswordHashLength);

            return string.Join("$", PasswordHashScheme, iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
        }

        /// <summary>
        /// 驗證密碼是否與 HashPassword 產生的雜湊相符（固定時間比較）
        /// </summary>
        /// <param name="password">密碼明文</param>
        /// <param name="passwordHash">HashPassword 產生的字串</param>
        /// <returns>是否相符；雜湊格式不正確時回傳 false</returns>
        public bool VerifyPassword(string password, string passwordHash)
        {
            if (password == null || !TryParsePasswordHash(passwordHash, out int iterations, out byte[] salt, out byte[] expectedHash))
            {
                return false;
            }

            byte[] actualHash = Pbkdf2Sha256(password, salt, iterations, expectedHash.Length);

            return Arrays.FixedTimeEquals(actualHash, expectedHash);
        }

        /// <summary>
        /// 判斷已儲存的密碼雜湊是否需要重新產生：不是 HashPassword 的格式（例如舊的 MD5 / SHA256），
        /// 或迭代次數低於指定值。建議在使用者登入驗證成功後檢查，若為 true 就用明文重新 HashPassword 並存回
        /// </summary>
        /// <param name="passwordHash">已儲存的密碼雜湊</param>
        /// <param name="iterations">目前要求的迭代次數，預設為 DefaultPasswordIterations</param>
        /// <returns>是否需要重新雜湊</returns>
        public bool PasswordNeedsRehash(string passwordHash, int iterations = DefaultPasswordIterations)
        {
            if (!TryParsePasswordHash(passwordHash, out int storedIterations, out byte[] _, out byte[] _))
            {
                return true;
            }

            return storedIterations < iterations;
        }

        /// <summary>
        /// 計算 MD5 雜湊（十六進位小寫字串） <br />
        /// 不建議用於新密碼：MD5 沒有 salt 且運算極快，新密碼請改用 HashPassword，此方法僅保留給既有資料比對 <br />
        /// 注意：字串以 Encoding.Default 轉為 bytes，在 .NET Framework 與 .NET Core 上對非 ASCII 字元的結果不同
        /// </summary>
        /// <param name="input"></param>
        /// <returns></returns>
        public string GetMd5Hash(string input)
        {
            using (MD5 md5Hasher = MD5.Create())
            {
                byte[] data = md5Hasher.ComputeHash(Encoding.Default.GetBytes(input));
                StringBuilder sBuilder = new StringBuilder();

                for (int i = 0; i < data.Length; i++)
                {
                    sBuilder.Append(data[i].ToString("x2"));
                }

                return sBuilder.ToString();
            }
        }

        /// <summary>
        /// 計算 SHA256 雜湊（字串以 UTF-16 轉為 bytes） <br />
        /// 不建議用於新密碼：沒有 salt 且運算極快，新密碼請改用 HashPassword，此方法僅保留給既有資料比對
        /// </summary>
        /// <param name="password">密碼明文</param>
        /// <returns></returns>
        public byte[] GetSha256Hash(string password)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(password);

            using (SHA256 sha256 = SHA256.Create())
            {
                return sha256.ComputeHash(bytes);
            }
        }

        /// <summary>
        /// 將初始向量調整為固定長度：不足時以 0 補滿，超過時截斷 <br />
        /// 舊版 Portable.BouncyCastle 會自動補 0，BouncyCastle.Cryptography 則會直接丟例外，
        /// 在這裡補齊才能讓既有的短初始向量產生與過去相同的密文
        /// </summary>
        /// <param name="iv">原始初始向量</param>
        /// <returns>長度固定為區塊大小的初始向量</returns>
        private static byte[] NormalizeIv(byte[] iv)
        {
            byte[] normalizedIv = new byte[IvLength];
            Array.Copy(iv, normalizedIv, Math.Min(iv.Length, IvLength));

            return normalizedIv;
        }

        private static byte[] DeriveKey(byte[] inputKey, string purpose, int length)
        {
            HkdfBytesGenerator generator = new HkdfBytesGenerator(new Sha256Digest());
            generator.Init(new HkdfParameters(inputKey, null, Encoding.ASCII.GetBytes($"Archer.Extension.SecurityHelper/v2/{purpose}")));

            byte[] key = new byte[length];
            generator.GenerateBytes(key, 0, length);

            return key;
        }

        private static byte[] GenerateRandomBytes(int length)
        {
            byte[] bytes = new byte[length];

            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            return bytes;
        }

        private static byte[] Pbkdf2Sha256(string password, byte[] salt, int iterations, int length)
        {
            Pkcs5S2ParametersGenerator generator = new Pkcs5S2ParametersGenerator(new Sha256Digest());
            generator.Init(Encoding.UTF8.GetBytes(password), salt, iterations);

            return ((KeyParameter)generator.GenerateDerivedMacParameters(length * 8)).GetKey();
        }

        private static bool TryParsePasswordHash(string passwordHash, out int iterations, out byte[] salt, out byte[] hash)
        {
            iterations = 0;
            salt = null;
            hash = null;

            if (string.IsNullOrEmpty(passwordHash))
            {
                return false;
            }

            string[] parts = passwordHash.Split('$');

            if (parts.Length != 4 || parts[0] != PasswordHashScheme)
            {
                return false;
            }

            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1)
            {
                return false;
            }

            try
            {
                salt = Convert.FromBase64String(parts[2]);
                hash = Convert.FromBase64String(parts[3]);
            }
            catch (FormatException)
            {
                return false;
            }

            return salt.Length > 0 && hash.Length > 0;
        }

        private static string EncryptV1(string data, byte[] key, byte[] iv)
        {
            byte[] inputBytes = Encoding.UTF8.GetBytes(data);
            IBufferedCipher cipher = CreateV1Cipher(true, key, iv);
            byte[] outputBytes = new byte[cipher.GetOutputSize(inputBytes.Length)];
            int length = cipher.ProcessBytes(inputBytes, outputBytes, 0);

            cipher.DoFinal(outputBytes, length);

            return Convert.ToBase64String(outputBytes);
        }

        private static string DecryptV1(string data, byte[] key, byte[] iv)
        {
            byte[] inputBytes = Convert.FromBase64String(data);
            IBufferedCipher cipher = CreateV1Cipher(false, key, iv);
            byte[] outputBytes = new byte[cipher.GetOutputSize(inputBytes.Length)];
            int length = cipher.ProcessBytes(inputBytes, outputBytes, 0);

            length += cipher.DoFinal(outputBytes, length);

            return Encoding.UTF8.GetString(outputBytes, 0, length);
        }

        private static IBufferedCipher CreateV1Cipher(bool forEncryption, byte[] key, byte[] iv)
        {
            IBufferedCipher cipher = new PaddedBufferedBlockCipher(new CbcBlockCipher(new RijndaelEngine(256)), new Pkcs7Padding());
            cipher.Init(forEncryption, new ParametersWithIV(new KeyParameter(key), iv, 0, IvLength));

            return cipher;
        }

        private static string EncryptV2(string data, byte[] key)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            byte[] nonce = GenerateRandomBytes(V2NonceLength);
            byte[] inputBytes = Encoding.UTF8.GetBytes(data);
            GcmBlockCipher cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(true, new AeadParameters(new KeyParameter(key), V2TagBits, nonce, V2AssociatedData));

            // 輸出格式：nonce || 密文 || 驗證標籤
            byte[] outputBytes = new byte[V2NonceLength + cipher.GetOutputSize(inputBytes.Length)];
            Array.Copy(nonce, outputBytes, V2NonceLength);
            int length = cipher.ProcessBytes(inputBytes, 0, inputBytes.Length, outputBytes, V2NonceLength);
            cipher.DoFinal(outputBytes, V2NonceLength + length);

            return V2Prefix + Convert.ToBase64String(outputBytes);
        }

        private static string DecryptV2(string data, byte[] key)
        {
            byte[] inputBytes = Convert.FromBase64String(data.Substring(V2Prefix.Length));

            if (inputBytes.Length < V2NonceLength + (V2TagBits / 8))
            {
                throw new InvalidCipherTextException("v2 ciphertext is too short.");
            }

            byte[] nonce = new byte[V2NonceLength];
            Array.Copy(inputBytes, nonce, V2NonceLength);

            GcmBlockCipher cipher = new GcmBlockCipher(new AesEngine());
            cipher.Init(false, new AeadParameters(new KeyParameter(key), V2TagBits, nonce, V2AssociatedData));

            int cipherTextLength = inputBytes.Length - V2NonceLength;
            byte[] outputBytes = new byte[cipher.GetOutputSize(cipherTextLength)];
            int length = cipher.ProcessBytes(inputBytes, V2NonceLength, cipherTextLength, outputBytes, 0);

            length += cipher.DoFinal(outputBytes, length);

            return Encoding.UTF8.GetString(outputBytes, 0, length);
        }

        private static bool IsV2(string data) => data != null && data.StartsWith(V2Prefix, StringComparison.Ordinal);

        private static bool TryDecrypt(string data, byte[] v1Key, byte[] v1Iv, byte[] v2Key, out string plainText)
        {
            plainText = null;

            if (data == null)
            {
                return false;
            }

            try
            {
                plainText = IsV2(data) ? DecryptV2(data, v2Key) : DecryptV1(data, v1Key, v1Iv);

                return true;
            }
            catch (Exception)
            {
                // 與舊版相同，任何解密錯誤（Base64 格式、填補、驗證標籤、金鑰長度）都視為解密失敗
                return false;
            }
        }

        /// <summary>
        /// 解密，失敗時原樣回傳輸入值（維持既有行為：未加密的設定值可直接傳入）
        /// </summary>
        private static string DecryptOrPassThrough(string data, byte[] v1Key, byte[] v1Iv, byte[] v2Key)
        {
            return TryDecrypt(data, v1Key, v1Iv, v2Key, out string plainText) ? plainText : data;
        }
    }
}
