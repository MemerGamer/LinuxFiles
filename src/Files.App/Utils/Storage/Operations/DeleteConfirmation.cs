// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Data.Enums;

namespace Files.App.Utils.Storage
{
	/// <summary>Decides whether the user is asked before items are deleted.</summary>
	public static class DeleteConfirmation
	{
		/// <param name="policy">The user's setting.</param>
		/// <param name="permanently">Whether the user asked for a permanent deletion.</param>
		/// <param name="inTrash">Whether the items are in the trash already.</param>
		/// <param name="canBeTrashed">Whether the items can be moved to the trash.</param>
		public static bool IsRequired(DeleteConfirmationPolicies policy, bool permanently, bool inTrash, bool canBeTrashed)
			=> policy is DeleteConfirmationPolicies.Always ||
				policy is DeleteConfirmationPolicies.PermanentOnly && (permanently || !canBeTrashed) ||
				// Even without questions nobody expects an item sent to the trash to be gone for good
				!permanently && !inTrash && !canBeTrashed;
	}
}
