// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;
using Files.App.Data.Enums;

namespace Files.App.Utils.Storage
{
	/// <summary>Decides whether the user is asked before items are deleted.</summary>
	public static class DeleteConfirmation
	{
		/// <summary>
		/// Whether a selection counts as being in the trash. A mixed one does not: it cannot go to the trash as a whole either, so the
		/// user is asked before its normal items are gone for good.
		/// </summary>
		public static bool IsInTrash(IReadOnlyCollection<string> paths, Func<string, bool> isUnderTrash)
			=> paths.Count > 0 && paths.All(isUnderTrash);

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
