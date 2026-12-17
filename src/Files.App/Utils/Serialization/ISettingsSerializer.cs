// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Utils.Serialization
{
	internal interface ISettingsSerializer
	{
		bool CreateFile(string path);

		string ReadFromFile();

		bool WriteToFile(string text);

		/// <summary>
		/// Copies a settings file that can't be read next to itself, before the next save replaces it. Earlier copies are kept.
		/// </summary>
		void KeepDamagedCopy();

		bool WithWriteLock(Func<bool> writeSettings);
	}
}
