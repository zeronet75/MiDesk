# Instala o quita el certificado público de firma de MiDesk en el almacén del
# equipo (requiere administrador) sin mostrar ventanas de confirmación.
# En el almacén LocalMachine Windows no pide aceptar la CA raíz.
#
#   .\Cert-MiDesk.ps1 -Action Install
#   .\Cert-MiDesk.ps1 -Action Uninstall

param([ValidateSet('Install', 'Uninstall')][string]$Action = 'Install')

$cerPath = Join-Path $PSScriptRoot 'MiDesk-CodeSigning.cer'
$stores = @('Root', 'TrustedPublisher')

if ($Action -eq 'Install') {
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cerPath)
    foreach ($name in $stores) {
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new($name, 'LocalMachine')
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        try { $store.Add($cert) } finally { $store.Close() }
    }
    exit 0
}

# Se quita del equipo y, por si instaló una versión anterior, también del usuario.
foreach ($location in 'LocalMachine', 'CurrentUser') {
    foreach ($name in $stores) {
        $store = [System.Security.Cryptography.X509Certificates.X509Store]::new($name, $location)
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        try {
            foreach ($c in @($store.Certificates)) {
                if ($c.Subject -like '*Juan Ramon Martin*') { $store.Remove($c) }
            }
        } finally { $store.Close() }
    }
}
exit 0
