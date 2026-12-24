// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Utils.Storage
{
	internal static class OperationStatus
	{
		/// <summary>
		/// The status of an operation after it reported another one. A failure stays: a later success is only that of the items that
		/// worked, and the user could delete the rest in the belief that it was moved.
		/// </summary>
		public static ReturnResult Next(ReturnResult current, FileSystemStatusCode reported)
			=> current < ReturnResult.Failed ? reported.ToStatus() : current;
	}
}
