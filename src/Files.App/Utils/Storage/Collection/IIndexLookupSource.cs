// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// A list items source that can answer <see cref="System.Collections.IList.Contains(object)"/> and
	/// <see cref="System.Collections.IList.IndexOf(object)"/> from a hash lookup for the length of a bulk operation.
	/// </summary>
	public interface IIndexLookupSource
	{
		/// <summary>
		/// Starts a scope in which Contains/IndexOf are O(1); dispose the result to end it. Scopes may nest.
		/// </summary>
		IDisposable BeginIndexLookup();
	}
}
