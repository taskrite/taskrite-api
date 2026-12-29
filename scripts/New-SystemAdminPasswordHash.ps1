param(
    [Parameter(Mandatory = $true)]
    [string]$Password
)

$iterations = 100000
$saltSize = 16
$keySize = 32
$salt = New-Object byte[] $saltSize
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $rng.GetBytes($salt)
}
finally {
    $rng.Dispose()
}

$deriveBytes = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($Password, $salt, $iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
try {
    $hash = $deriveBytes.GetBytes($keySize)
}
finally {
    $deriveBytes.Dispose()
}

"PBKDF2-SHA256$($([char]36))$iterations$($([char]36))$([Convert]::ToBase64String($salt))$($([char]36))$([Convert]::ToBase64String($hash))"
