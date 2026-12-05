// dnlib: See LICENSE.txt for more info

// .NET 9+ has System.Threading.Lock which conflicts with our Lock class
global using Lock = dnlib.Threading.Lock;
