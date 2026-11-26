using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

// Grants exactly one local account right; it never replaces the machine's security policy.

/// <summary>
/// Grants the Windows service-logon right to the selected account through the Local Security Authority
/// API.
/// </summary>
public static class MachiningMonitorServiceRights
{

    /// <summary>
    /// Matches the native LSA object-attribute layout used when opening the local security policy.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public IntPtr Root, Name;
        public uint Attributes;
        public IntPtr Security, Quality;
    }

    /// <summary>
    /// Represents a counted native UTF-16 string passed to LSA account-right operations.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length, MaximumLength;
        public IntPtr Buffer;
    }

    /// <summary>Opens a Windows security policy handle with only the access needed to grant an account right.</summary>
    [DllImport("advapi32.dll")]
    private static extern uint LsaOpenPolicy(IntPtr system, ref ObjectAttributes attributes, uint access, out IntPtr policy);

    /// <summary>Adds the specified service-logon right to the resolved account SID without replacing its existing rights.</summary>
    [DllImport("advapi32.dll")]
    private static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, UnicodeString[] rights, uint count);

    /// <summary>Releases the native local security policy handle after the account-right operation.</summary>
    [DllImport("advapi32.dll")]
    private static extern uint LsaClose(IntPtr policy);

    /// <summary>Converts an LSA status into a Windows error code for a readable managed exception.</summary>
    [DllImport("advapi32.dll")]
    private static extern uint LsaNtStatusToWinError(uint status);

    /// <summary>Grants the selected account the local right to log on as a Windows service without replacing other policy entries.</summary>
    /// <param name = "sidText">Canonical SID of the service account, resolved before this privileged operation.</param>
    public static void GrantLogonAsService(string sidText)
    {
        var sid = new SecurityIdentifier(sidText);
        var bytes = new byte[sid.BinaryLength];
        sid.GetBinaryForm(bytes, 0);
        var attributes = new ObjectAttributes();
        attributes.Length = (uint)Marshal.SizeOf(typeof(ObjectAttributes));
        IntPtr policy;
        var result = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x00000810, out policy);
        if (result != 0)
            throw new Win32Exception((int)LsaNtStatusToWinError(result));
        var text = "SeServiceLogonRight";
        var buffer = Marshal.StringToHGlobalUni(text);
        try
        {
            var right = new UnicodeString
            {
                Length = (ushort)(text.Length * 2),
                MaximumLength = (ushort)((text.Length + 1) * 2),
                Buffer = buffer
            };
            result = LsaAddAccountRights(policy, bytes, new[] { right }, 1);
            if (result != 0)
                throw new Win32Exception((int)LsaNtStatusToWinError(result));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            LsaClose(policy);
        }
    }
}
