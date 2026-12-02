# Archer.Extension
NUGET package | UITC每個專案都會用的方法獨立出來放這

## .Net version
.NET Standard 2.0

## Using
```C#
using Archer.Extension
```

## IdentityHelper
自然人與法人身分識別工具

| function name | paramter type | return type | description |
| --- | --- | --- | --- |
| DetermineEntityType | string | EntityType | 判斷身分證號或統一編號屬於自然人還是法人 |
| IsValidNationalId | string | bool | 驗證台灣身分證號格式及檢查碼 |
| IsValidBusinessRegistrationNumber | string | bool | 驗證台灣統一編號格式及檢查碼（採財政部修正後「可被 5 整除」的檢查邏輯） |

EntityType enum:
- `NaturalPerson` (自然人)
- `LegalEntity` (法人)  
- `Unknown` (未知或無效)

extension methods:
```C#
string nationalId = "A123456789";
string businessId = "53212539";

// 使用extension methods
bool isNatural = nationalId.IsNaturalPerson();
bool isLegal = businessId.IsLegalEntity();
EntityType type = nationalId.GetEntityType();
bool validNationalId = nationalId.IsValidNationalId();
bool validBusinessId = businessId.IsValidBusinessNumber();

// 使用靜態方法
EntityType type2 = IdentityHelper.DetermineEntityType("A123456789");
bool valid = IdentityHelper.IsValidNationalId("A123456789");
```

## Security helper
an encrypting and decryting helper

| function name | paramter type | return type | description |
| --- | --- | --- | --- |
| EncryptConn / EncryptData | string | string | v1 加密：相同明文永遠得到相同密文，可用於資料庫相等比對 |
| EncryptConnV2 / EncryptDataV2 | string | string | v2 加密（AES-256-GCM）：每次結果不同、可偵測竄改，密文以 `v2:` 開頭 |
| DecryptConn / DecryptData | string | string | 解密 v1、v2 皆可；失敗時原樣回傳輸入值 |
| TryDecryptConn / TryDecryptData | string, out string | bool | 解密 v1、v2 皆可；失敗時回傳 false |
| ComputeLookupHash | string | string | 查詢用雜湊（HMAC-SHA256），搭配 v2 欄位做相等查詢 |
| HashPassword | string, int | string | 密碼雜湊（PBKDF2-HMAC-SHA256 + 隨機 salt，預設 600000 次） |
| VerifyPassword | string, string | bool | 驗證密碼 |
| PasswordNeedsRehash | string, int | bool | 判斷已存的密碼雜湊是否需要重新產生 |
| GetMd5Hash | string | string | 僅供比對既有資料，新密碼請用 HashPassword |
| GetSha256Hash | string | byte[] | 僅供比對既有資料，新密碼請用 HashPassword |

example:
```C#
string _keyConn = "keyConn";
string _ivConn = "ivConn";
string _keyData = "keyData";
string _ivData = "ivData";

SecurityHelper helper = new SecurityHelper(_keyConn, _ivConn, _keyData, _ivData);

string connectionString = "connection string";

string encryptedConnectionString = helper.EncryptConn(connectionString);
string decryptedConnectionString = helper.DecryptConn(encryptedConnectionString);
```

### v1 與 v2 加密
- v1 使用固定初始向量，相同明文永遠得到相同密文，所以可以用 `WHERE 欄位 = @密文` 查詢，但也因此能從密文看出哪些資料相同，且無法偵測竄改。
- v2 每次加密都使用隨機 nonce，並帶有驗證標籤。金鑰錯誤或資料被竄改時 `TryDecrypt...` 會回傳 false。
- v2 金鑰由建構子的 keyConn / keyData 衍生，不需要新增設定。`DecryptConn` / `DecryptData` 兩種格式都能解，所以既有 v1 資料不需要一次全部轉換。
- 需要相等查詢的欄位若要改用 v2，請另外新增一欄存 `ComputeLookupHash` 的結果，查詢改比對該欄位：

```C#
// 寫入
string encryptedId = helper.EncryptDataV2(nationalId);
string nationalIdHash = helper.ComputeLookupHash(nationalId);

// 查詢
repository.Query<Customer>(param: new { NationalIdHash = helper.ComputeLookupHash(nationalId) });
```

### 密碼雜湊
```C#
// 註冊或變更密碼
string passwordHash = helper.HashPassword(password);

// 登入
bool isValid = helper.VerifyPassword(password, passwordHash);
```

既有 MD5 / SHA256 密碼的轉換方式：登入時先用舊方法比對，成功後若 `PasswordNeedsRehash(已存的雜湊)` 為 true，就用剛輸入的明文呼叫 `HashPassword` 並存回。之後該使用者改用 `VerifyPassword` 驗證。

## JwtHelper
| function name | paramter type | return type | description |
| --- | --- | --- | --- |
| GenerateToken | object | Exception? | Generate token by token model
| ValidateToken | string | bool | validate token |

## DatabaseHelper
| function name | paramter type | return type | description |
| --- | --- | --- | --- |
| CreateConnectionBy | string, DatabaseTypeEnum | IDbConnection | create IDbConnection by connection string |

## WatermarkHelper
命名空間: `Archer.Extension.Images`

| function | name | description |
| --- | --- | --- |
| AddWatermarkToImages | 給圖片增加浮水印 |
| RemoveWatermark | [實驗性功能] 移除浮水印 |

### 給圖片增加浮水印
```C#
using Archer.Extension.Images;

string base64Image = string.Empty;
using (FileStream fs = new FileStream(@"D:\暫時\IMG_0123.jpg", FileMode.Open, FileAccess.Read))
{
    byte[] buffer = new byte[fs.Length];
    fs.Read(buffer, 0, buffer.Length);

    base64Image = Convert.ToBase64String(buffer);
}

WatermarkHelper watermarkHelper = new WatermarkHelper();

string[] watermarkImages = watermarkHelper.AddWatermarkToImages(new string[] { base64Image },
    "想按摩師傅的小腿肚，嘿嘿嘿",
    new Font(FontFamily.GenericSerif, 50, FontStyle.Bold, GraphicsUnit.Pixel),
    Color.FromArgb(127, 0, 153, 153),
    WatermarkPosition.MiddleCenter);
```

### 移除浮水印
```C#
// 浮水印顏色
Color watermarkColor = Color.FromArgb(127, 0, 153, 153);

// 顏色相似度閾值
int threshold = 100;

string removedResult = watermarkHelper.RemoveWatermark(watermarkImages[0], watermarkColor, threshold);

byte[] buffer2 = Convert.FromBase64String(removedResult);

using (FileStream fs2 = new FileStream($@"D:\暫時\IMG_0123_watermarked_removedResult.jpg", FileMode.Create, FileAccess.Write))
{
    fs2.Write(buffer2, 0, buffer2.Length);
}
```

## Extension method  

Some useful extension method     
    
| function name | paramter type | return type | 
| --- | --- | --- | 
| ThrowIfNull | object | Exception? |
| GetDescription | Enum | string |
| IsNaturalPerson | string | bool |
| IsLegalEntity | string | bool |
| GetEntityType | string | EntityType |
| IsValidNationalId | string | bool |
| IsValidBusinessNumber | string | bool |

example: 
```C#
users.ThrowIfNull(nameof(users));

// 自然人法人判斷
string id = "A123456789";
bool isNatural = id.IsNaturalPerson();  // True
EntityType type = id.GetEntityType();   // EntityType.NaturalPerson
```
